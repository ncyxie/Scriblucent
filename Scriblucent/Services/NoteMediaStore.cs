using System.IO;
using System.Security.Cryptography;
using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>Immutable picture files shared by both note editors, packages and history.</summary>
internal static class NoteMediaStore
{
    private static readonly Dictionary<string,int> Leases = new(StringComparer.OrdinalIgnoreCase);
    internal static IDisposable Retain(string directory, string file)
    {
        var path = Resolve(directory,file) ?? throw new InvalidDataException("Invalid picture path.");
        lock (Leases) Leases[path] = Leases.GetValueOrDefault(path)+1;
        return new Lease(path);
    }
    internal static bool IsRetained(string directory, string file)
    { var path=Resolve(directory,file); lock (Leases) return path is not null && Leases.ContainsKey(path); }
    private sealed class Lease(string path) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            lock (Leases)
            {
                if (_disposed) return; _disposed=true;
                if (Leases.GetValueOrDefault(path)>1) Leases[path]--; else Leases.Remove(path);
            }
        }
    }
    internal static string? Resolve(string? directory, string? file)
        => !string.IsNullOrWhiteSpace(directory) && !string.IsNullOrWhiteSpace(file)
            && file == Path.GetFileName(file) && file is not "." and not ".." && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            ? Path.Combine(directory, file) : null;

    internal static byte[]? Read(NoteImageAttachment image, string directory)
    {
        if (Resolve(directory, image.DataFilePath) is { } path && File.Exists(path)) return File.ReadAllBytes(path);
        return string.IsNullOrEmpty(image.Data) ? null : Convert.FromBase64String(image.Data);
    }

    internal static string Put(string directory, Guid id, byte[] bytes)
    {
        if (bytes.Length == 0) throw new InvalidDataException("The picture is empty.");
        Directory.CreateDirectory(directory);
        var file = FileName(id, bytes);
        var path = Path.Combine(directory, file);
        if (File.Exists(path)) return file;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            try { File.Move(temporary, path, false); }
            catch (IOException) when (File.Exists(path)) { }
            return file;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static string FileName(Guid id, byte[] bytes)
        => id.ToString("N") + "-" + Convert.ToHexString(SHA256.HashData(bytes))[..16] + Extension(bytes);

    internal static string PutFile(string directory, Guid id, string source)
    {
        using var input = File.OpenRead(source);
        return PutFile(directory, id, source, input);
    }

    /// <summary>A file of any length, read once: its name says what it holds, so it is known at the end.</summary>
    internal static string PutFile(string directory, Guid id, string name, Stream input)
    {
        Directory.CreateDirectory(directory);
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension.Length > 16 || extension.Any(c => c != '.' && !char.IsAsciiLetterOrDigit(c))) extension = ".bin";
        var temporary = Path.Combine(directory, id.ToString("N") + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using var hash = SHA256.Create();
            using (var output = File.Create(temporary))
            using (var hashed = new CryptoStream(output, hash, CryptoStreamMode.Write)) input.CopyTo(hashed);
            var file = id.ToString("N") + "-" + Convert.ToHexString(hash.Hash!)[..16] + extension;
            var destination = Path.Combine(directory, file);
            if (!File.Exists(destination)) File.Move(temporary, destination, false);
            return file;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void RestoreFile(string directory, string file, byte[] bytes)
    {
        var path = Resolve(directory, file) ?? throw new InvalidDataException("Invalid attachment filename.");
        Directory.CreateDirectory(directory);
        if (File.Exists(path))
        {
            using var existing = File.OpenRead(path);
            if (!SHA256.HashData(existing).SequenceEqual(SHA256.HashData(bytes))) throw new InvalidDataException("Conflicting attachment bytes.");
            return;
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, path, false); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Extension(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 })) return ".png";
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return ".jpg";
        if (bytes.AsSpan().StartsWith("GIF8"u8)) return ".gif";
        if (bytes.AsSpan().StartsWith("BM"u8)) return ".bmp";
        if (bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return ".webp";
        return ".img";
    }
}
