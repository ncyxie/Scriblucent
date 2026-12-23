using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

/// <summary>A file on a disk that does not answer: Windows lets whoever opens it wait until it is
/// released (a batch oplock), as a sleeping or busy disk does.</summary>
internal sealed class HeldFile : IDisposable
{
    private const uint RequestBatchOplock = 0x00090008, Overlapped = 0x40000000, ReadAttributes = 0x80, ShareAll = 7, OpenExisting = 3;
    private const int Pending = 997;
    private readonly SafeFileHandle _file;
    private readonly ManualResetEvent _wanted = new(false);
    private readonly IntPtr _overlapped;
    // A window that stands still waiting for the file could not release it: it is told from its long pause.
    private readonly Timer _end;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);

    internal HeldFile(string path)
    {
        _file = CreateFile(path, ReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, Overlapped, IntPtr.Zero);
        if (_file.IsInvalid) throw new Win32Exception();
        _overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        Marshal.StructureToPtr(new NativeOverlapped { EventHandle = _wanted.SafeWaitHandle.DangerousGetHandle() }, _overlapped, false);
        if (DeviceIoControl(_file, RequestBatchOplock, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, _overlapped) || Marshal.GetLastWin32Error() is not Pending)
            throw new IOException("The file could not be held: something else has it open.");
        _end = new Timer(_ => Release(), null, 10_000, Timeout.Infinite);
    }

    /// <summary>Someone is waiting to open the file.</summary>
    internal bool IsWanted => _wanted.WaitOne(0);
    internal void Release() => _file.Dispose();

    public void Dispose()
    {
        _end.Dispose();
        Release();
        // The request ends with its handle; only then is its memory free.
        _wanted.WaitOne(1000);
        Marshal.FreeHGlobal(_overlapped); _wanted.Dispose();
    }
}
