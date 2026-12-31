using System.Runtime.InteropServices;
using System.Security.AccessControl;

using Microsoft.Win32.SafeHandles;

using Notaro.Inputs;

namespace Notaro.Invocations;

/// <summary>
/// A pipe, a device or a log that several invocations may write at once. In a file, the system appends every line as a whole:
/// a stream would remember its own position and overwrite what others added meanwhile.
/// </summary>
internal sealed partial class EventDestination : IAsyncDisposable
{
    private const int Interrupted = 4;
    private readonly Stream? _stream;
    private readonly SafeFileHandle? _file;

    private EventDestination(Stream? stream, SafeFileHandle? file) => (_stream, _file) = (stream, file);

    /// <summary>Opening a named pipe waits for its reader.</summary>
    public static EventDestination Open(string path)
    {
        var stream = new FileStream(path, new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0 });
        if (!stream.CanSeek)
        {
            return new EventDestination(stream, null);
        }

        stream.Dispose();
        if (OperatingSystem.IsWindows())
        {
            // With no other right to write, Windows ignores the position and appends.
            return new EventDestination(new FileInfo(path).Create(FileMode.OpenOrCreate, FileSystemRights.AppendData | FileSystemRights.Synchronize, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None, null), null);
        }

        // O_WRONLY | O_APPEND | O_CLOEXEC
        int descriptor = MaterializedTree.OpenDescriptor(path, 0x1 | (OperatingSystem.IsMacOS() ? 0x8 | 0x1000000 : 0x400 | 0x80000));
        return descriptor >= 0 ? new EventDestination(null, new SafeFileHandle(descriptor, ownsHandle: true)) : throw new IOException(Marshal.GetLastPInvokeErrorMessage());
    }

    public async Task WriteAsync(byte[] line)
    {
        if (_stream is not null)
        {
            await _stream.WriteAsync(line).ConfigureAwait(false);
            await _stream.FlushAsync().ConfigureAwait(false);
            return;
        }

        for (int written = 0; written < line.Length;)
        {
            nint count = Write(_file!, ref line[written], line.Length - written);
            written += count > 0 ? (int)count : Marshal.GetLastPInvokeError() == Interrupted ? 0 : throw new IOException(Marshal.GetLastPInvokeErrorMessage());
        }
    }

    public async ValueTask DisposeAsync()
    {
        _file?.Dispose();
        if (_stream is not null)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static partial nint Write(SafeFileHandle file, ref byte data, nint length);
}