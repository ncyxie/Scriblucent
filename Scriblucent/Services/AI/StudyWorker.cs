using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Channels;
using Scriblucent.AI.Protocol;

namespace Scriblucent.Services.AI;

/// <summary>The note's part does not fit the model.</summary>
internal sealed class AiTooLongException() : Exception("The prompt does not fit the model.");

/// <summary>The model in its own process, so that whatever happens there, the app goes on. It serves one run
/// at a time and stays loaded a while after it.</summary>
internal sealed class StudyWorker : IStudyModel, IDisposable
{
    private static readonly TimeSpan StaysLoaded = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Loading = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FirstWord = TimeSpan.FromMinutes(5); // a processor reads a long note slowly
    private static readonly TimeSpan NextWord = TimeSpan.FromSeconds(60);

    private readonly Timer _idle;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _connecting = new(1, 1), _aside = new(1, 1);
    private Connection? _connection;
    private AiModel _model = AiModel.Faster;
    private string? _asked, _card;
    private int _graphicsFailures, _runs;
    private bool _disposed;

    public StudyWorker() => _idle = new Timer(_ => Close(_connection));

    /// <summary>The graphics card gave up, so the processor goes on.</summary>
    public event Action? Slower;

    /// <summary>What it runs on now, told with every question: a graphics card's name, "" for the processor.</summary>
    public event Action<string>? RunsOn;

    /// <summary>A run begins. The graphics card gets a new chance, unless it failed twice in a row.</summary>
    /// <param name="card">The graphics card's name; null for the processor.</param>
    public async Task BeginAsync(AiModel model, string? card, CancellationToken cancel = default)
    {
        // A question asked aside is answered first: it may need another model.
        await _aside.WaitAsync(cancel);
        try
        {
            Use(model, card);
            _runs++;
        }
        finally { _aside.Release(); }
    }

    private void Use(AiModel model, string? card)
    {
        if (card != _asked) _graphicsFailures = 0;
        (_model, _asked) = (model, card);
        _card = _graphicsFailures >= 2 ? null : card;
        if (_connection is { } old && (old.Model != model || old.Card != _card)) Close(old);
    }

    /// <summary>A run ended: the model stays ready for the next one for a while.</summary>
    public void End()
    {
        _runs--;
        Rest();
    }

    private void Rest() { if (_runs == 0 && !_disposed) _idle.Change(StaysLoaded, Timeout.InfiniteTimeSpan); }

    /// <summary>One short question that belongs to no run. During a run the model at work answers it, whichever it is.</summary>
    public async Task<StudyAnswer> AskAsideAsync(StudyAsk ask, AiModel model, string? card, CancellationToken cancel)
    {
        await _aside.WaitAsync(cancel);
        try
        {
            if (_runs == 0) Use(model, card);
            return await AskAsync(ask, _ => Task.FromResult(true), cancel);
        }
        finally
        {
            Rest();
            _aside.Release();
        }
    }

    /// <summary>Loads the model ahead of a question asked aside. During a run one is loaded already.</summary>
    public async Task LoadAsideAsync(AiModel model, string? card)
    {
        await _aside.WaitAsync();
        try
        {
            if (_runs > 0) return;
            _idle.Change(Timeout.Infinite, Timeout.Infinite);
            Use(model, card);
            await ConnectAsync(CancellationToken.None);
        }
        finally
        {
            Rest();
            _aside.Release();
        }
    }

    public async Task<StudyAnswer> AskAsync(StudyAsk ask, Func<string, Task<bool>> line, CancellationToken cancel)
    {
        _idle.Change(Timeout.Infinite, Timeout.Infinite);
        while (true)
        {
            var handed = false;
            Connection? connection = null;
            try
            {
                connection = await ConnectAsync(cancel);
                RunsOn?.Invoke(connection.Found);
                var answer = await connection.AskAsync(ask, x => { handed = true; return line(x); }, cancel);
                if (connection.OnGraphics) _graphicsFailures = 0;
                return answer;
            }
            catch (WorkerFailedException failed)
            {
                Close(connection);
                cancel.ThrowIfCancellationRequested();
                // Something asked meanwhile may have met the same failure and dealt with it already.
                if (_card is not null) { _card = null; _graphicsFailures++; Slower?.Invoke(); }
                else if (failed.OnProcessor) throw;
                // What was handed over stays; the look for what was passed over finds the rest.
                if (handed) return new(true, []);
            }
        }
    }

    private async Task<Connection> ConnectAsync(CancellationToken cancel)
    {
        // Two that ask at once wait for the same model to load.
        await _connecting.WaitAsync(cancel);
        try
        {
            if (_connection is { IsAlive: true } ready) return ready;
            Close(_connection);
            var connection = new Connection(_model, _card);
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _connection = connection;
            }
            try { await connection.StartAsync(cancel); }
            catch { Close(connection); throw; }
            return connection;
        }
        finally { _connecting.Release(); }
    }

    private void Close(Connection? connection)
    {
        lock (_sync) { if (_connection == connection) _connection = null; }
        connection?.Dispose();
    }

    public void Dispose()
    {
        lock (_sync) _disposed = true;
        _idle.Dispose();
        Close(_connection);
    }

    private sealed class WorkerFailedException(string message, bool onProcessor, Exception? inner = null) : Exception(message, inner)
    {
        public bool OnProcessor => onProcessor;
    }

    /// <summary>One worker process with one model.</summary>
    /// <param name="card">A graphics card's name; null for the processor.</param>
    private sealed class Connection(AiModel model, string? card) : IDisposable
    {
        private readonly ConcurrentDictionary<string, Channel<WorkerResponse>> _answers = new();
        private readonly SemaphoreSlim _writing = new(1, 1);
        private Process? _process;
        private NamedPipeClientStream? _pipe;
        private volatile bool _ended;

        public AiModel Model => model;
        public string? Card => card;
        public bool OnGraphics => card is not null;

        /// <summary>The card it does run on; "" for the processor.</summary>
        public string Found { get; private set; } = "";
        public bool IsAlive => !_ended && _pipe is { IsConnected: true };

        private WorkerFailedException Failed(string why, Exception? inner = null) => new(why, !OnGraphics, inner);

        public async Task StartAsync(CancellationToken cancel)
        {
            var name = $"scriblucent-ai-worker-{Guid.NewGuid():N}";
            var file = Path.Combine(AppContext.BaseDirectory, "AIWorker", "Scriblucent.AI.Worker.exe");
            try
            {
                _process = Process.Start(new ProcessStartInfo(file, ["--pipe", name, "--backend", OnGraphics ? "vulkan" : "cpu"]) { UseShellExecute = false, CreateNoWindow = true })!;
                WorkerProcessJobObject.Track(_process);
                try { _process.PriorityClass = ProcessPriorityClass.BelowNormal; } // the app stays smooth while the model works
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                _pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await _pipe.ConnectAsync(10000, cancel);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw Failed("The worker did not start.", ex); }
            var answers = _answers[""] = Channel.CreateUnbounded<WorkerResponse>();
            _ = ReadAsync(new WorkerLineReader(_pipe));
            await SendAsync(new WorkerStartRequest { ModelPath = AiModelFiles.PathOf(model), ContextSize = model.ContextSize, Card = card ?? "" });
            switch (await NextAsync(answers, Loading, cancel))
            {
                case WorkerErrorResponse error: throw Failed(error.Message);
                case WorkerStartedResponse started: Found = started.Card; break;
            }
        }

        public async Task<StudyAnswer> AskAsync(StudyAsk ask, Func<string, Task<bool>> line, CancellationToken cancel)
        {
            var id = Guid.NewGuid().ToString("N");
            var answers = _answers[id] = Channel.CreateUnbounded<WorkerResponse>();
            var text = new StringBuilder();
            var done = false;
            try
            {
                await SendAsync(new WorkerGenerateRequest
                {
                    RequestId = id, Prompt = model.Wrap(ask.Prompt), Stops = model.Stops, Grammar = ask.Form, Seed = ask.Seed, Letters = ask.Letters,
                    MaxTokens = ask.Letters ? 128 : model.MaxTokens, Temperature = model.Temperature, TopP = model.TopP, TopK = model.TopK
                });
                for (var wait = FirstWord; ; wait = NextWord)
                    switch (await NextAsync(answers, wait, cancel))
                    {
                        case WorkerTokenResponse token:
                            text.Append(token.Text);
                            for (int end; (end = text.ToString().IndexOf('\n')) >= 0;)
                            {
                                var finished = text.ToString(0, end);
                                text.Remove(0, end + 1);
                                cancel.ThrowIfCancellationRequested();
                                if (!await line(finished)) return new(false, []);
                            }
                            // Going in circles without a line break: the reader is shown it and stops it.
                            if (text.Length > 800) { await line(text.ToString()); return new(false, []); }
                            break;
                        case WorkerGenerateCompleteResponse complete:
                            done = true;
                            foreach (var stop in model.Stops) text.Replace(stop, "");
                            if (!complete.Cut && text.Length > 0) await line(text.ToString());
                            return new(complete.Cut, complete.Picks);
                        case WorkerErrorResponse error:
                            done = true;
                            throw error.TooLong ? new AiTooLongException() : Failed(error.Message);
                    }
            }
            finally
            {
                _answers.TryRemove(id, out _);
                if (!done && IsAlive) await SendAsync(new WorkerCancelRequest { RequestId = id });
            }
        }

        private async Task<WorkerResponse> NextAsync(Channel<WorkerResponse> answers, TimeSpan wait, CancellationToken cancel)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            patience.CancelAfter(wait);
            try { return await answers.Reader.ReadAsync(patience.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw Failed("The worker went silent."); }
            catch (ChannelClosedException) { throw Failed("The worker ended."); }
        }

        private async Task SendAsync(WorkerRequest request)
        {
            await _writing.WaitAsync();
            try { await WorkerWire.WriteRequestAsync(_pipe!, request); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { if (request is not WorkerCancelRequest) throw Failed("The worker ended.", ex); }
            finally { _writing.Release(); }
        }

        private async Task ReadAsync(WorkerLineReader reader)
        {
            try
            {
                while (await reader.ReadResponseAsync() is { } response)
                    if (_answers.TryGetValue(response.RequestId, out var answers)) answers.Writer.TryWrite(response);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or System.Text.Json.JsonException) { }
            _ended = true;
            foreach (var answers in _answers.Values) answers.Writer.TryComplete();
        }

        public void Dispose()
        {
            _ended = true;
            _pipe?.Dispose();
            try { if (_process is { HasExited: false }) _process.Kill(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            _process?.Dispose();
        }
    }
}
