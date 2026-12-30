using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Scriblucent.Services;

/// <summary>
/// Pictures a pasted page or an imported note only points at, downloaded because somebody asked for
/// them. Only from public web addresses: a note cannot make the app reach into the home network.
/// </summary>
internal static class OnlinePictures
{
    private const int Largest = 25 * 1024 * 1024, AtOnce = 6;

    internal static HttpClient Client { get; set; } = Create();

    private static HttpClient Create()
    {
        var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, UseProxy = true, MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(8), ConnectCallback = ConnectAsync })
            { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/png,image/jpeg,image/webp,image/svg+xml,image/gif,image/*;q=0.8");
        return client;
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellation)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellation);
        // The person's own proxy may well be on this computer; the addresses asked for may not.
        var proxy = context.InitialRequestMessage.RequestUri is { } uri ? HttpClient.DefaultProxy.GetProxy(uri) : null;
        var isProxy = proxy is not null && string.Equals(proxy.IdnHost, context.DnsEndPoint.Host, StringComparison.OrdinalIgnoreCase);
        var open = isProxy ? addresses : [.. addresses.Where(IsPublic)];
        if (open.Length == 0) throw new HttpRequestException("Not a public address.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(open, context.DnsEndPoint.Port, cancellation); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast);
        return address.GetAddressBytes() is not ([0 or 10 or 127 or >= 224, ..] or [100, >= 64 and <= 127, ..] or [169, 254, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..]);
    }

    /// <summary>The picture's bytes, or null when it cannot be had.</summary>
    private static async Task<byte[]?> DownloadAsync(string address, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        try
        {
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > Largest || response.Content.Headers.ContentType?.MediaType is "text/html") return null;
            await using var body = await response.Content.ReadAsStreamAsync(cancellation);
            using var bytes = new MemoryStream();
            var part = new byte[81920];
            for (int read; (read = await body.ReadAsync(part, cancellation)) > 0;)
            {
                if (bytes.Length + read > Largest) return null;
                bytes.Write(part, 0, read);
            }
            return bytes.Length > 0 ? bytes.ToArray() : null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or SocketException or OperationCanceledException) { return null; }
    }

    /// <summary>Several, some at a time. Those that cannot be had, or not within the time each or all may take, are left out.</summary>
    internal static async Task<IReadOnlyDictionary<string, byte[]>> DownloadAsync(IReadOnlyCollection<string> addresses, TimeSpan each, TimeSpan all, IProgress<int>? done = null, CancellationToken cancellation = default)
    {
        var pictures = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        var count = 0;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        end.CancelAfter(all);
        await Parallel.ForEachAsync(addresses, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellation }, async (address, token) =>
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, end.Token);
            limit.CancelAfter(each);
            if (await DownloadAsync(address, limit.Token) is { } bytes) pictures[address] = bytes;
            done?.Report(Interlocked.Increment(ref count));
        });
        return pictures;
    }
}
