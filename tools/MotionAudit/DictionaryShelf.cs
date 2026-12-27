using System.IO;
using System.Net;
using System.Net.Http;

/// <summary>Where dictionaries come from in the checks: a folder instead of the network, or nowhere at all.</summary>
internal sealed class DictionaryShelf(string? folder = null) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        await Task.Delay(400, cancel);
        var file = folder is null ? null : Path.Combine(folder, Path.GetFileName(request.RequestUri!.LocalPath));
        return File.Exists(file) ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(await File.ReadAllBytesAsync(file, cancel)) } : new(HttpStatusCode.NotFound);
    }
}
