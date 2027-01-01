using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

namespace Notaro.Storage;

/// <summary>Atomic replacement and interprocess locks. Readers see the old or the new content, never a part of it.</summary>
internal static partial class DurableFile
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    /// <summary>The caller must hold the lock that protects <paramref name="path"/>: the temporary name is fixed, so an interrupted write leaves at most one file.</summary>
    public static async Task ReplaceAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(path)!;
        string temporary = path + ".tmp";
        FileStream stream = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }

        await RetryAsync(() => File.Move(temporary, path, overwrite: true), onlyOnWindows: true, cancellationToken).ConfigureAwait(false);
        FlushDirectory(directory);
    }

    /// <summary>Writes new files and returns when all of them are durable. They have no name that a reader knows yet.</summary>
    /// <remarks>
    /// Flushing each file right after writing it makes Windows write its log once for each file. After all have been written,
    /// the first flush does that for many, and the others find little to do.
    /// </remarks>
    public static void WriteNew(IReadOnlyCollection<(string Path, byte[] Content)> files, CancellationToken cancellationToken)
    {
        var options = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Environment.ProcessorCount };
        _ = Parallel.ForEach(files, options, static file =>
        {
            using SafeFileHandle handle = File.OpenHandle(file.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            RandomAccess.Write(handle, file.Content, 0);
        });
        _ = Parallel.ForEach(files, options, static file =>
        {
            using SafeFileHandle handle = File.OpenHandle(file.Path, FileMode.Open, FileAccess.Write, FileShare.Read);
            RandomAccess.FlushToDisk(handle);
        });
    }

    /// <summary>
    /// Moves durable files to a folder that has none of these names. The caller must hold the lock that protects it.
    /// </summary>
    /// <param name="source">Is moved as a whole when the target does not exist yet.</param>
    /// <param name="names">All files of the source that may be moved.</param>
    public static async Task MoveAsync(string source, string target, IReadOnlyCollection<string> names, bool complete, CancellationToken cancellationToken)
    {
        if (names.Count == 0)
        {
            return;
        }

        if (!complete || !TryMoveDirectory(source, target))
        {
            CreateDirectory(target);
            foreach (string name in names)
            {
                await RetryAsync(() => File.Move(Path.Combine(source, name), Path.Combine(target, name)), onlyOnWindows: true, cancellationToken).ConfigureAwait(false);
            }

            FlushDirectory(target);
        }
    }

    private static bool TryMoveDirectory(string source, string target)
    {
        if (Directory.Exists(target))
        {
            return false;
        }

        try
        {
            // Its entries must be durable before it gets its name.
            FlushDirectory(source);
            Directory.Move(source, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Somebody has just created the target, or has a file of the source open on Windows.
            return false;
        }

        FlushDirectory(Path.GetDirectoryName(target)!);
        return true;
    }

    /// <summary>
    /// Flushes one more file after all moves. Windows cannot flush a folder, but NTFS logs changes in order, so this also writes
    /// the earlier moves, as the flush of each next file does when files are replaced one by one.
    /// </summary>
    /// <param name="directory">On the same volume, for a temporary file.</param>
    public static void FlushMoves(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            WriteNew([(Path.Combine(directory, "moved"), [0])], CancellationToken.None);
        }
    }

    public static async Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        if (Directory.Exists(path))
        {
            await RetryAsync(() => Directory.Delete(path, recursive: true), onlyOnWindows: true, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Returns null when the file does not exist.</summary>
    public static async Task<byte[]?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            // Sharing deletion lets a writer replace the file while it is being read on Windows.
            FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            await using (stream.ConfigureAwait(false))
            {
                byte[] content = new byte[stream.Length];
                await stream.ReadExactlyAsync(content, cancellationToken).ConfigureAwait(false);
                return content;
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Released by the operating system when the process dies.</summary>
    public static async Task<IDisposable> LockAsync(string path, CancellationToken cancellationToken)
    {
        FileStream? stream = null;
        await RetryAsync(() => stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0), onlyOnWindows: false, cancellationToken).ConfigureAwait(false);
        return stream!;
    }

    public static void CreateDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            return;
        }

        if (Path.GetDirectoryName(path) is { Length: > 0 } parent)
        {
            CreateDirectory(parent);
            Directory.CreateDirectory(path);
            FlushDirectory(parent);
        }
    }

    private static async Task RetryAsync(Action action, bool onlyOnWindows, CancellationToken cancellationToken)
    {
        long deadline = Environment.TickCount64 + (long)s_timeout.TotalMilliseconds;
        while (true)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (e is IOException and not (FileNotFoundException or DirectoryNotFoundException) or UnauthorizedAccessException)
            {
                // Windows reports a file that somebody has open as access denied; elsewhere that is a permission problem.
                bool contention = OperatingSystem.IsWindows() || (e is IOException && !onlyOnWindows);
                if (!contention || Environment.TickCount64 > deadline)
                {
                    throw;
                }
            }

            await Task.Delay(Random.Shared.Next(2, 20), cancellationToken).ConfigureAwait(false);
        }
    }

    // Makes a rename durable. Windows has no equivalent; there, durability after power loss depends on the file system.
    private static void FlushDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        int descriptor = Open(path, 0);
        if (descriptor < 0)
        {
            throw new IOException($"The directory '{path}' cannot be opened (error {Marshal.GetLastPInvokeError()}).");
        }

        int result = Fsync(descriptor);
        int error = Marshal.GetLastPInvokeError();
        _ = Close(descriptor);

        // Some file systems do not support flushing directories (EINVAL).
        if (result != 0 && error != 22)
        {
            throw new IOException($"The directory '{path}' cannot be flushed (error {error}).");
        }
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int Fsync(int descriptor);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int descriptor);
}