using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Scriblucent.AI.Protocol;

namespace Scriblucent.AI.Worker;

internal sealed class PromptTooLongException() : Exception("The prompt does not fit the model.");

/// <summary>The loaded model, and one answer from it at a time.</summary>
internal sealed class ModelRunner : IDisposable
{
    private readonly LLamaWeights _weights;
    private readonly ModelParams _parameters;
    private readonly int[][] _letters;

    /// <param name="card">As in <see cref="WorkerStartRequest.Card"/>.</param>
    public ModelRunner(string modelPath, int contextSize, bool graphics, string card)
    {
        var threads = Math.Max(1, Environment.ProcessorCount / 2);
        _parameters = new ModelParams(modelPath)
        {
            ContextSize = (uint)contextSize,
            GpuLayerCount = graphics ? -1 : 0,
            Threads = threads,
            BatchThreads = threads
        };
        if (graphics)
        {
            (var device, Card) = Find(card);
            _parameters.Devices.Add(device);
        }
        _weights = LLamaWeights.LoadFromFile(_parameters);
        // "A" and " A" are different pieces to the model.
        _letters = [.. "ABCDEF".Select(letter => new[] { $" {letter}", $"{letter}" }
            .Select(text => _weights.Tokenize(text, false, false, Encoding.UTF8)).Where(pieces => pieces.Length == 1).Select(pieces => (int)pieces[0]).ToArray())];
    }

    /// <summary>As in <see cref="WorkerStartedResponse.Card"/>.</summary>
    public string Card { get; } = "";

    public void Dispose() => _weights.Dispose();

    /// <summary>The card of that name, else the first separate one, else the one built into the processor.</summary>
    /// <returns>What the library calls it ("Vulkan1"), and its name.</returns>
    private static (string Device, string Card) Find(string card)
    {
        var devices = Enumerable.Range(0, (int)NativeApi.ggml_backend_dev_count()).Select(i => NativeApi.ggml_backend_dev_get((nuint)i))
            .Where(device => ggml_backend_dev_type(device) is Separate or BuiltIn).ToList();
        if (devices.Count == 0) throw new InvalidOperationException("No graphics card was found.");
        var names = CardNames.Of([.. devices.Select(device => Marshal.PtrToStringUTF8(ggml_backend_dev_description(device))!.Trim())]);
        var at = names.ToList().IndexOf(card);
        if (at < 0) at = Math.Max(0, devices.FindIndex(device => ggml_backend_dev_type(device) == Separate));
        return (Marshal.PtrToStringUTF8(NativeApi.ggml_backend_dev_name(devices[at]))!, names[at]);
    }

    private const int Separate = 1, BuiltIn = 2;

    [DllImport("ggml-base")]
    private static extern IntPtr ggml_backend_dev_description(IntPtr device);

    [DllImport("ggml-base")]
    private static extern int ggml_backend_dev_type(IntPtr device);

    /// <param name="piece">Takes each piece as it is written.</param>
    public async Task<WorkerGenerateCompleteResponse> AnswerAsync(WorkerGenerateRequest request, Func<string, Task> piece, CancellationToken cancel)
    {
        var length = _weights.Tokenize(request.Prompt, false, true, Encoding.UTF8).Length;
        var most = Math.Min(request.MaxTokens, (int)_parameters.ContextSize! - length - 8);
        if (most < Math.Min(request.MaxTokens, 200)) throw new PromptTooLongException();
        // An exam comes while a quiz is being written: beside that one's memory it takes only what it needs.
        var parameters = request.Letters ? _parameters with { ContextSize = (uint)(length + most + 8 + 511) / 512 * 512 } : _parameters;

        var picks = new List<float[]>();
        using var inner = new DefaultSamplingPipeline
        {
            Temperature = request.Temperature,
            TopP = request.TopP,
            TopK = request.TopK,
            MinP = 0,
            Seed = request.Seed,
            Grammar = new Grammar(request.Grammar, "root")
        };
        ISamplingPipeline sampling = request.Letters ? new LetterPipeline(inner, _letters, picks) : inner;
        var executor = new StatelessExecutor(_weights, parameters) { ApplyTemplate = false };
        var written = 0;
        await foreach (var text in executor.InferAsync(request.Prompt, new InferenceParams { MaxTokens = most, AntiPrompts = request.Stops, SamplingPipeline = sampling }, cancel))
        {
            written++;
            await piece(text);
            cancel.ThrowIfCancellationRequested();
        }
        return new() { RequestId = request.RequestId, Cut = written >= most, Picks = picks };
    }

    /// <summary>Notes, for each letter the model answers with, how likely it held all the letters, before any limits of ours.</summary>
    private sealed class LetterPipeline(ISamplingPipeline inner, int[][] letters, List<float[]> picks) : ISamplingPipeline
    {
        private float[] _room = [];

        public LLamaToken Sample(SafeLLamaContextHandle context, int index)
        {
            var token = inner.Sample(context, index);
            if (!letters.Any(x => x.Contains((int)token))) return token;
            var logits = context.GetLogitsIth(index);
            if (_room.Length < logits.Length) _room = new float[logits.Length];
            var room = _room.AsSpan(0, logits.Length);
            TensorPrimitives.Subtract(logits, logits[(int)token], room);
            TensorPrimitives.Exp(room, room);
            var all = TensorPrimitives.Sum<float>(room);
            picks.Add([.. letters.Select(x => x.Sum(i => _room[i]) / all)]);
            return token;
        }

        public void Apply(SafeLLamaContextHandle context, LLamaTokenDataArray data) => inner.Apply(context, data);
        public void Reset() => inner.Reset();
        public void Accept(LLamaToken token) => inner.Accept(token);
        public void Dispose() => inner.Dispose();
    }
}
