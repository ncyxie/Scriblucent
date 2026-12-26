using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Scriblucent.Services.AI;

/// <param name="Percent">Null while the finished file is being checked.</param>
internal readonly record struct AiDownload(int? Percent);

/// <summary>The models on this computer: fetching, checking and removing them.</summary>
internal static class AiModelFiles
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(2) };
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    // Checking gigabytes takes seconds, so a file is checked once a session, unless it changed.
    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written)> Checked = new(StringComparer.OrdinalIgnoreCase);

    static AiModelFiles() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("Scriblucent/1.0 (+https://github.com/ncyxie/Scriblucent)");

    /// <summary>Probes put another in its place.</summary>
    public static string Folder { get; internal set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent", "Models");

    public static string PathOf(AiModel model) => Path.Combine(Folder, model.FileName);

    /// <summary>A quick look; <see cref="EnsureAsync"/> checks every byte.</summary>
    public static bool IsHere(AiModel model) => new FileInfo(PathOf(model)) is { Exists: true } file && file.Length == model.Size;

    /// <summary>The files nothing here will use: of earlier versions, and all of them once AI is switched off.</summary>
    public static IReadOnlyList<FileInfo> Unused(bool aiIsOn)
        => [.. AiModel.OldFiles.Concat(aiIsOn ? [] : AiModel.All.Select(model => model.FileName)).Select(name => new FileInfo(Path.Combine(Folder, name))).Where(file => file.Exists)];

    public static void Delete(AiModel model)
    {
        Checked.TryRemove(PathOf(model), out _);
        foreach (var path in new[] { PathOf(model), PathOf(model) + ".download" })
            if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Makes sure the model is here and whole. A download that broke off goes on where it stopped,
    /// also after the app was closed; one the person stops is removed.</summary>
    public static Task EnsureAsync(AiModel model, IProgress<AiDownload>? progress, CancellationToken cancel)
    {
        AiFeatureGate.ThrowIfDisabled();
        return EnsureAsync(model, PathOf(model), progress, cancel);
    }

    internal static async Task EnsureAsync(AiModel model, string path, IProgress<AiDownload>? progress, CancellationToken cancel)
    {
        await OneAtATime.WaitAsync(cancel);
        try
        {
            if (File.Exists(path))
            {
                if (IsChecked(path)) return;
                progress?.Report(new(null));
                if (await IsWholeAsync(path, model, cancel)) { Remember(path); return; }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var partial = path + ".download";
            await DownloadAsync(model, partial, progress, cancel);
            progress?.Report(new(null));
            if (!await IsWholeAsync(partial, model, cancel))
            {
                File.Delete(partial);
                throw new InvalidDataException("The downloaded model is damaged.");
            }
            File.Move(partial, path, overwrite: true);
            Remember(path);
        }
        finally { OneAtATime.Release(); }
    }

    private static bool IsChecked(string path) => Checked.TryGetValue(path, out var seen) && new FileInfo(path) is var file && seen == (file.Length, file.LastWriteTimeUtc);
    private static void Remember(string path) => Checked[path] = new FileInfo(path) is var file ? (file.Length, file.LastWriteTimeUtc) : default;

    internal static async Task<bool> IsWholeAsync(string path, AiModel model, CancellationToken cancel)
    {
        if (new FileInfo(path).Length != model.Size) return false;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancel)).Equals(model.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task DownloadAsync(AiModel model, string partial, IProgress<AiDownload>? progress, CancellationToken cancel)
    {
        long Have() => new FileInfo(partial) is { Exists: true } file ? file.Length : 0;
        if (Have() > model.Size) File.Delete(partial);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(partial))!).AvailableFreeSpace;
        if (free < model.Size - Have() + (200L << 20)) throw new AiNoSpaceException(model.Size - Have() - free + (200L << 20));
        try
        {
            // Another try is worth it as long as more keeps coming; three that brought nothing end it.
            for (var failed = 0; Have() < model.Size;)
            {
                var before = Have();
                try { await FetchAsync(model.Urls.ElementAt(failed % 2), partial, before, model.Size, progress, cancel); }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !cancel.IsCancellationRequested)
                {
                    failed = Have() > before ? 1 : failed + 1;
                    if (failed == 3) throw new HttpRequestException(ex.Message, ex);
                    await Task.Delay(TimeSpan.FromSeconds(failed * 2), cancel);
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            File.Delete(partial);
            throw;
        }
    }

    private static async Task FetchAsync(string url, string partial, long from, long size, IProgress<AiDownload>? progress, CancellationToken cancel)
    {
        for (var hop = 0; hop < 5; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (from > 0) request.Headers.Range = new RangeHeaderValue(from, null);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                // Each hop is looked at: a redirect must not lead just anywhere.
                url = new Uri(new Uri(url), response.Headers.Location ?? throw new HttpRequestException("A redirect to nowhere.")).ToString();
                if (!IsAllowed(url, redirected: true)) throw new InvalidOperationException($"A redirect to a site that is not allowed: {url}");
                continue;
            }
            response.EnsureSuccessStatusCode();
            var goesOn = response.StatusCode == HttpStatusCode.PartialContent;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var file = new FileStream(partial, goesOn ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            var have = goesOn ? from : 0;
            var last = -1;
            var buffer = new byte[1 << 17];
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            while (true)
            {
                silence.CancelAfter(Silence);
                var read = await source.ReadAsync(buffer, silence.Token);
                if (read == 0) return;
                await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                if ((have += read) > size) throw new InvalidDataException("The download is larger than the model.");
                var percent = (int)(have * 100 / size);
                if (percent != last) progress?.Report(new(last = percent));
            }
        }
        throw new HttpRequestException("Too many redirects.");
    }

    /// <summary>Hugging Face and its mirror, and, once they send us there, Hugging Face's own file servers.</summary>
    internal static bool IsAllowed(string url, bool redirected)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        bool Under(string host) => uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase);
        return Under("huggingface.co") || Under("hf-mirror.com") || redirected && Under("hf.co");
    }
}

internal sealed class AiNoSpaceException(long missing) : IOException("Not enough free disk space for the model.")
{
    public long Missing => missing;
}
