using System.IO;
using System.Text;

namespace Scriblucent.Services;

/// <summary>Writes a file via a temp-file-then-rename so a crash or power loss mid-write can never
/// leave the real path holding a truncated/corrupt file - the rename either fully lands or doesn't. What was
/// written is on the disk itself before that: Windows may do the rename first, and a power loss would leave zeros.</summary>
internal static class AtomicFileWriter
{
    public static void WriteAllText(string path, string content) => Write(path, stream => stream.Write(Encoding.UTF8.GetBytes(content)));

    /// <summary>Writes <paramref name="write"/>'s stream content to <paramref name="path"/> via the
    /// same temp-file-then-rename, streaming - no full-content string or byte array in memory
    /// (the notes store can be tens of MB of photo Base64).</summary>
    public static void Write(string path, Action<Stream> write)
    {
        var tempPath = path + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            write(stream);
            stream.Flush(flushToDisk: true);
        }
        File.Move(tempPath, path, overwrite: true);
    }
}
