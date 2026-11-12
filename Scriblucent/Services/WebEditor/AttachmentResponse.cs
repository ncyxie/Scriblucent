using System.IO;

namespace Scriblucent.Services.WebEditor;

/// <summary>A bounded file response: video seeking and large PDFs do not require a byte-array copy.</summary>
internal sealed record AttachmentResponse(Stream? Body, int Status, string Headers)
{
    internal static AttachmentResponse Open(string path, string mime, string? range)
    {
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var length = file.Length; long start = 0, end = Math.Max(0, length - 1);
        var partial = !string.IsNullOrEmpty(range);
        if (partial)
        {
            var value = range!.StartsWith("bytes=", StringComparison.Ordinal) ? range[6..].Split('-') : [];
            var valid = value.Length == 2 && !range.Contains(',') && length > 0;
            if (valid && value[0].Length == 0)
            { valid = long.TryParse(value[1], out var suffix) && suffix > 0; if (valid) start = Math.Max(0, length - suffix); }
            else if (valid)
            { valid = long.TryParse(value[0], out start) && start >= 0 && start < length; if (value[1].Length > 0) valid &= long.TryParse(value[1], out end) && end >= start; end = Math.Min(end, length - 1); }
            if (!valid) { file.Dispose(); return new(null, 416, $"Content-Range: bytes */{length}\r\n"); }
        }
        file.Position = start;
        var count = length == 0 ? 0 : end - start + 1;
        var headers = $"Content-Type: {mime}\r\nContent-Length: {count}\r\nAccept-Ranges: bytes\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: https://editor.scriblucent\r\nAccess-Control-Expose-Headers: Accept-Ranges, Content-Length, Content-Range\r\n";
        if (partial) headers += $"Content-Range: bytes {start}-{end}/{length}\r\n";
        return new(new LimitedStream(file, count), partial ? 206 : 200, headers);
    }

    private sealed class LimitedStream(Stream source, long length) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        { var read = source.Read(buffer, offset, (int)Math.Min(count, length - _position)); _position += read; return read; }
        public override int Read(Span<byte> buffer)
        { var read = source.Read(buffer[..(int)Math.Min(buffer.Length, length - _position)]); _position += read; return read; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) source.Dispose(); base.Dispose(disposing); }
    }
}
