using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Scriblucent.Services.AI;

/// <summary>Everything the app knows about one model: another model is another entry in <see cref="All"/>.</summary>
/// <param name="Key">How settings and made sets name it; never changes.</param>
/// <param name="NameKey">What a person calls it: "Best quality", "Faster".</param>
/// <param name="Need">The memory it needs, in bytes, as Unsloth, who make the files, give it for 4 bits: https://unsloth.ai/docs/models/qwen3.5</param>
internal sealed record AiModel(string Key, string NameKey, string TextKey, string FileName, long Size, string Sha256, string Source, long Need)
{
    private const long Gigabyte = 1L << 30;

    public static readonly AiModel Best = new("Qwen3.5-9B", "AiModelBest", "AiModelBestText", "Qwen3.5-9B-Q4_K_M.gguf", 5680522464,
        "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8", "unsloth/Qwen3.5-9B-GGUF", 6 * Gigabyte + Gigabyte / 2);

    public static readonly AiModel Faster = new("Qwen3.5-4B", "AiModelFaster", "AiModelFasterText", "Qwen3.5-4B-Q4_K_M.gguf", 2740937888,
        "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", "unsloth/Qwen3.5-4B-GGUF", 5 * Gigabyte + Gigabyte / 2);

    public static readonly IReadOnlyList<AiModel> All = [Best, Faster];

    /// <summary>As it is kept in what it made: "Qwen3.5 9B".</summary>
    public string FullName => Key.Replace('-', ' ');

    public static AiModel? Find(string? key) => All.FirstOrDefault(model => string.Equals(model.Key, key, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<string> Urls => new[] { "huggingface.co", "hf-mirror.com" }.Select(host => $"https://{host}/{Source}/resolve/main/{FileName}?download=true");

    // How it is spoken to. Both are of one family and take the same.

    /// <summary>Qwen thinks aloud unless its thinking is already closed; the grammar does not hold while it thinks.</summary>
    public string Wrap(string prompt) => $"<|im_start|>user\n{prompt}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";

    public IReadOnlyList<string> Stops { get; } = ["<|im_end|>"];
    public int ContextSize => 8192;
    public int MaxTokens => 3000;
    public float Temperature => .4f;
    public float TopP => .5f;
    public int TopK => 40;

    // Which one suits this computer

    /// <summary>What Windows itself takes; our own guess.</summary>
    private const long ForWindows = 2 * Gigabyte + Gigabyte / 2;

    /// <summary>All the memory a computer must have, the graphics card's counted in, for this one to be offered.</summary>
    public long Least => Need + ForWindows;

    /// <summary>It fits on the graphics card, so it is quick.</summary>
    public bool RunsWell(Computer computer) => computer.Graphics >= Need;

    /// <summary>It works, though without <see cref="RunsWell"/> one would wait.</summary>
    public bool Runs(Computer computer) => computer.Memory + computer.Graphics >= Least;

    /// <summary>The best one that will be quick, else the lightest.</summary>
    public static AiModel Suggested(Computer computer) => Best.RunsWell(computer) ? Best : Faster;

    /// <param name="Memory">Installed, in bytes.</param>
    /// <param name="Graphics">Of the largest graphics card; 0 when Windows does not say.</param>
    internal readonly record struct Computer(long Memory, long Graphics);

    /// <summary>This computer; probes put another in its place.</summary>
    public static Computer Here { get; internal set; } = new(InstalledMemory(), GraphicsMemory());

    /// <summary>What models of earlier versions left on the disk.</summary>
    public static readonly IReadOnlyList<string> OldFiles = ["Qwen3.5-0.8B-Q4_K_M.gguf", "Qwen3.5-2B-Q5_K_M.gguf"];

    private static long InstalledMemory() => GetPhysicallyInstalledSystemMemory(out var kilobytes) ? (long)kilobytes * 1024 : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    private static long GraphicsMemory()
    {
        long most = 0;
        try
        {
            using var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in cards?.GetSubKeyNames().Where(x => x.All(char.IsDigit)) ?? [])
            {
                using var card = cards!.OpenSubKey(name);
                if (card?.GetValue("HardwareInformation.qwMemorySize") is long size) most = Math.Max(most, size);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
        return most;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);
}
