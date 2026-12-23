using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Threading;

namespace Scriblucent.Services;

/// <summary>A library's file as it is to be: copied from the library, so another thread may write it.</summary>
/// <param name="Write">Writes the file's content; the same each time.</param>
/// <param name="First">What must be on the disk before it.</param>
internal sealed record LibraryContent(string Path, Action<Stream> Write, Action? First = null);

/// <summary>
/// Writes one library's file away from the window's thread: one write at a time, each of the latest state.
/// What is asked for while a write runs goes with the next one. Everything but the write itself happens on
/// the thread that asks. A write that would change nothing is not made.
/// </summary>
/// <param name="capture">The library as it stands; null when it must not be written.</param>
/// <param name="written">Told whether each write was made, before those who asked for it.</param>
internal sealed class LibraryWriter(Func<LibraryContent?> capture, Action<bool>? written = null)
{
    private readonly List<Action<bool>> _asking = [];
    /// <summary>How many of those, from the first, the write under way is for.</summary>
    private int _answering;
    private Task<bool>? _write;
    private bool _asked;
    /// <summary>What tells the content the file is known to hold: every field of it counts.</summary>
    private Task<byte[]?>? _stored;

    /// <summary>Something asked for is not on the disk yet.</summary>
    internal bool Busy => _asked || _write is not null;

    /// <summary>Asks for the library to be written, once what is being done now is done.</summary>
    /// <param name="done">Told later, never from within this call, whether it was.</param>
    internal void Save(Action<bool>? done = null)
    {
        if (done is not null) _asking.Add(done);
        if (_asked) return;
        _asked = true;
        if (_write is null) Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, Start);
    }

    /// <summary>The library was just read: until it changes there is nothing to write, though this app
    /// would write the file differently.</summary>
    internal void Loaded()
    {
        var content = capture();
        _stored = content is null ? null : Task.Run(() => (byte[]?)Hash(content));
    }

    private void Start()
    {
        if (!_asked || _write is not null) return;
        _asked = false;
        _answering = _asking.Count;
        LibraryContent? content = null;
        try { content = capture(); }
        catch (Exception error) { CrashLog.Append("LibrarySave", error); }
        var write = _write = Task.Run(() => content is not null && Put(content));
        var screen = Dispatcher.CurrentDispatcher;
        write.ContinueWith(_ => screen.BeginInvoke(() => Complete(write)), TaskScheduler.Default);
    }

    /// <summary>How long a write is tried again: a virus scanner, a backup or a folder being synced has the
    /// file open for a moment, and Windows does not let it be replaced meanwhile.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);

    private bool Put(LibraryContent content)
    {
        var began = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                content.First?.Invoke();
                var hash = Hash(content);
                if (_stored?.Result is { } stored && stored.AsSpan().SequenceEqual(hash) && File.Exists(content.Path)) return true;
                Directory.CreateDirectory(Path.GetDirectoryName(content.Path)!);
                AtomicFileWriter.Write(content.Path, content.Write);
                _stored = Task.FromResult<byte[]?>(hash);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && Stopwatch.GetElapsedTime(began) < Patience)
            {
                Thread.Sleep(25);
            }
            catch (Exception error)
            {
                CrashLog.Append("LibrarySave", error);
                return false;
            }
        }
    }

    private static byte[] Hash(LibraryContent content)
    {
        using var hash = SHA256.Create();
        using (var hashing = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write)) content.Write(hashing);
        return hash.Hash!;
    }

    private void Complete(Task<bool> write)
    {
        if (!ReferenceEquals(_write, write)) return;
        _write = null;
        written?.Invoke(write.Result);
        // One that failed with another waiting is not over: the next write holds its changes too.
        if (write.Result || !_asked)
        {
            var answered = _asking.GetRange(0, _answering);
            _asking.RemoveRange(0, _answering);
            // What cannot be saved is put back by those who asked: the last change first.
            if (!write.Result) answered.Reverse();
            foreach (var done in answered) done(write.Result);
        }
        Start();
    }

    /// <summary>Waits, with the window's thread, until all that was asked for is written: only for
    /// something that cannot go on before (a tab or the app closing). False when the time ended first.</summary>
    internal bool Finish(TimeSpan limit)
    {
        var began = Stopwatch.GetTimestamp();
        while (Busy)
        {
            Start();
            var left = limit - Stopwatch.GetElapsedTime(began);
            if (_write is not { } write || !write.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero)) return false;
            Complete(write);
        }
        return true;
    }
}
