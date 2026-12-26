using System.IO.Pipes;
using System.Runtime.InteropServices;
using LLama.Native;

namespace Scriblucent.AI.Worker;

internal static class Program
{
    static async Task<int> Main(string[] args)
    {
        var pipeName = GetPipeName(args);
        var requestedBackend = GetArgument(args, "--backend") ?? "cpu";
        var selfTest = args.Contains("--self-test", StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(pipeName) && !selfTest)
        {
            Console.Error.WriteLine("Usage: Scriblucent.AI.Worker.exe --pipe <pipeName>");
            return 1;
        }

        var useVulkan = string.Equals(requestedBackend, "vulkan", StringComparison.OrdinalIgnoreCase)
            && RuntimeInformation.ProcessArchitecture == Architecture.X64;

        NativeLibraryConfig.All
            .WithCuda(false)
            .WithVulkan(useVulkan)
            .WithAutoFallback(!useVulkan);

        try
        {
            if (selfTest)
            {
                // Invoking NativeApi loads and initializes the real native backend, unlike a pipe handshake.
                var information = Marshal.PtrToStringUTF8(NativeApi.llama_print_system_info());
                if (string.IsNullOrWhiteSpace(information)) throw new InvalidOperationException("Native system information is empty.");
                Console.WriteLine($"Native backend OK ({RuntimeInformation.ProcessArchitecture}, {(useVulkan ? "Vulkan" : "CPU")}): {information}");
                return 0;
            }
            await RunPipeServerAsync(pipeName, useVulkan);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Worker fatal error: {ex.Message}");
            return 1;
        }
    }

    private static string GetPipeName(string[] args) => GetArgument(args, "--pipe") ?? "";

    private static string? GetArgument(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }

        return null;
    }

    private static bool IsValidPipeName(string pipeName)
    {
        // Host generates scriblucent-ai-worker-{Guid:N} (32 hex chars). Enforce to prevent
        // directory-junction style abuse when worker is invoked manually.
        if (string.IsNullOrWhiteSpace(pipeName))
            return false;

        return System.Text.RegularExpressions.Regex.IsMatch(
            pipeName,
            @"^scriblucent-ai-worker-[0-9a-fA-F]{32}$");
    }

    private static bool IsAllowedModelPath(string modelPath)
    {
        try
        {
            var full = Path.GetFullPath(modelPath);
            var modelsRoot = Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Scriblucent", "Models"));
            var assetsRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Assets", "Models"));

            return IsWithinRoot(full, modelsRoot)
                || IsWithinRoot(full, assetsRoot);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsWithinRoot(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative)
               && !string.Equals(relative, "..", StringComparison.Ordinal)
               && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static async Task RunPipeServerAsync(string pipeName, bool useVulkan)
    {
        if (!IsValidPipeName(pipeName))
            throw new ArgumentException($"Invalid pipe name '{pipeName}'.", nameof(pipeName));

        await using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync();
        await new WorkerSession(server, useVulkan, IsAllowedModelPath).RunAsync();
    }
}
