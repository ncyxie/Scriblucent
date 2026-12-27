using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Scriblucent.AI.Protocol;

namespace Scriblucent.AI.Worker;

/// <summary>Everything the app asks over one connection. The worker ends with it.</summary>
internal sealed class WorkerSession(Stream pipe, bool graphics, Func<string, bool> isAllowedModel)
{
    private readonly Channel<WorkerRequest> _requests = Channel.CreateUnbounded<WorkerRequest>();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    private ModelRunner? _model;

    public async Task RunAsync()
    {
        var reading = ReadAsync();
        try
        {
            await foreach (var request in _requests.Reader.ReadAllAsync())
                await HandleAsync(request);
            await reading;
        }
        finally { _model?.Dispose(); }
    }

    /// <summary>Reads all the time, so that a cancel is heard while the model writes.</summary>
    private async Task ReadAsync()
    {
        var reader = new WorkerLineReader(pipe);
        try
        {
            while (await reader.ReadRequestAsync() is { } request)
            {
                if (request is WorkerCancelRequest cancel)
                {
                    if (_running.TryGetValue(cancel.RequestId, out var source)) source.Cancel();
                    continue;
                }
                if (request is WorkerGenerateRequest generate) _running[generate.RequestId] = new();
                _requests.Writer.TryWrite(request);
            }
        }
        catch (IOException) { /* The app is gone. */ }
        foreach (var source in _running.Values) source.Cancel();
        _requests.Writer.Complete();
    }

    private async Task HandleAsync(WorkerRequest request)
    {
        switch (request)
        {
            case WorkerStartRequest start: await StartAsync(start); break;
            case WorkerGenerateRequest generate: await AnswerAsync(generate); break;
        }
    }

    private async Task StartAsync(WorkerStartRequest start)
    {
        try
        {
            if (!isAllowedModel(start.ModelPath)) throw new InvalidOperationException($"Not a model of this app: {start.ModelPath}");
            _model?.Dispose();
            _model = null;
            _model = new(start.ModelPath, start.ContextSize, graphics, start.Card);
            await SendAsync(new WorkerStartedResponse { Card = _model.Card });
        }
        catch (Exception ex) when (ex is not IOException)
        {
            await SendAsync(new WorkerErrorResponse { Message = ex.Message });
        }
    }

    private async Task AnswerAsync(WorkerGenerateRequest request)
    {
        var cancel = _running[request.RequestId];
        var waiting = new StringBuilder();
        var since = Stopwatch.StartNew();
        async Task FlushAsync()
        {
            if (waiting.Length > 0) await SendAsync(new WorkerTokenResponse { RequestId = request.RequestId, Text = waiting.ToString() });
            waiting.Clear();
            since.Restart();
        }
        try
        {
            if (_model is null) throw new InvalidOperationException("No model is loaded.");
            var complete = await _model.AnswerAsync(request, async piece =>
            {
                waiting.Append(piece);
                if (piece.Contains('\n') || since.ElapsedMilliseconds >= 100) await FlushAsync();
                while (_requests.Reader.TryRead(out var meanwhile)) await HandleAsync(meanwhile);
            }, cancel.Token);
            await FlushAsync();
            await SendAsync(complete);
        }
        catch (OperationCanceledException) { /* Nobody waits for the rest. */ }
        catch (Exception ex) when (ex is not IOException)
        {
            await SendAsync(new WorkerErrorResponse { RequestId = request.RequestId, Message = ex.Message, TooLong = ex is PromptTooLongException });
        }
        finally
        {
            _running.TryRemove(request.RequestId, out _);
            cancel.Dispose();
        }
    }

    private Task SendAsync(WorkerResponse response) => WorkerWire.WriteResponseAsync(pipe, response);
}
