using System.Runtime.InteropServices;
using System.Security.Cryptography;

using Microsoft.Win32.SafeHandles;

namespace Notaro.Inputs;

/// <summary>Reads what is actually on disk below one scope. It never follows a link and never leaves the scope.</summary>
internal static partial class MaterializedTree
{
    private const int MaximumLinks = 40;

    /// <param name="executable">Decides the mode of a regular file. The argument is the mode on disk, null on Windows.</param>
    /// <param name="isEntry">Whether a path belongs to the snapshot itself.</param>
    public static SnapshotEntry Read(string scope, string path, Func<bool?, bool> executable, Func<string, bool> isEntry)
    {
        string physical = Physical(scope, path);
        FileSystemInfo info = new FileInfo(physical);
        if (info.LinkTarget is { } target)
        {
            return new LinkEntry(path, OperatingSystem.IsWindows() ? target.Replace('\\', '/') : target);
        }

        try
        {
            // Below a link there is no file of the scope. What the link leads to counts only through the link's own entry.
            if (FindLinkedParent(scope, path) is { } parent)
            {
                return isEntry(parent) ? new AbsentEntry(path) : throw Snapshot.Unsupported(path, $"its folder '{parent}' is a link that the snapshot does not cover");
            }

            if (IsMissing(physical))
            {
                return new AbsentEntry(path);
            }

            using FileStream stream = Open(physical);
            if (!IsRegular(stream))
            {
                throw Snapshot.Unsupported(path, "it is not a regular file");
            }

            bool? mode = OperatingSystem.IsWindows() ? null : (File.GetUnixFileMode(stream.SafeFileHandle) & UnixFileMode.UserExecute) != 0;
            return new FileEntry(path, executable(mode), Convert.ToHexStringLower(SHA256.HashData(stream)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NotaroException(DiagnosticCodes.InputUnsupported, $"'{path}' cannot be fingerprinted: {e.Message}", e);
        }
    }

    /// <summary>Every link must lead to something that is an entry itself. Otherwise its content would escape the snapshot.</summary>
    public static void ValidateLinks(string scope, IReadOnlyCollection<SnapshotEntry> entries)
    {
        if (!entries.Any(static e => e is LinkEntry))
        {
            return;
        }

        var covered = new Dictionary<string, SnapshotEntry>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal) { "" };
        foreach (SnapshotEntry entry in entries.Where(static e => e is not AbsentEntry))
        {
            covered[entry.Path] = entry;
            for (int slash = entry.Path.LastIndexOf('/'); slash > 0 && directories.Add(entry.Path[..slash]); slash = entry.Path.LastIndexOf('/', slash - 1))
            {
            }
        }

        foreach (LinkEntry link in entries.OfType<LinkEntry>())
        {
            Follow(link);
        }

        void Follow(LinkEntry link)
        {
            var current = new List<string>(link.Path.Split('/')[..^1]);
            var rest = new Stack<string>();
            Push(link.Target);
            for (int links = 0; rest.TryPop(out string? segment);)
            {
                if (segment is "" or ".")
                {
                    continue;
                }

                if (segment == "..")
                {
                    if (current.Count == 0)
                    {
                        throw Snapshot.Unsupported(link.Path, "the link leaves the fingerprinted scope");
                    }

                    current.RemoveAt(current.Count - 1);
                    continue;
                }

                current.Add(segment);
                if (covered.GetValueOrDefault(string.Join('/', current)) is LinkEntry next)
                {
                    if (++links > MaximumLinks)
                    {
                        throw Snapshot.Unsupported(link.Path, "the link is cyclic");
                    }

                    current.RemoveAt(current.Count - 1);
                    Push(next.Target);
                }
            }

            string target = string.Join('/', current);
            if (!covered.ContainsKey(target) && !directories.Contains(target))
            {
                throw Snapshot.Unsupported(link.Path, "the target of the link does not exist or is not covered by the snapshot");
            }

            void Push(string target)
            {
                if (target.Length == 0 || target[0] == '/' || Path.IsPathRooted(target))
                {
                    throw Snapshot.Unsupported(link.Path, "the link is absolute");
                }

                foreach (string s in target.Split('/').Reverse())
                {
                    rest.Push(s);
                }
            }
        }
    }

    public static string Physical(string scope, string path) => Path.Combine(scope, OperatingSystem.IsWindows() ? path.Replace('/', '\\') : path);

    /// <summary>The outermost one. Everything below it is somewhere else.</summary>
    private static string? FindLinkedParent(string scope, string path)
    {
        for (int slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
        {
            if (new DirectoryInfo(Physical(scope, path[..slash])).LinkTarget is not null)
            {
                return path[..slash];
            }
        }

        return null;
    }

    /// <summary>Only what certainly does not exist, or became a folder, is missing. Anything that cannot be examined throws.</summary>
    private static bool IsMissing(string physical)
    {
        try
        {
            return File.GetAttributes(physical).HasFlag(FileAttributes.Directory);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
    }

    // Opening a named pipe normally would wait for a writer.
    internal static FileStream Open(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        }

        // O_NONBLOCK | O_CLOEXEC | O_NOFOLLOW: it was no link a moment ago, and must still be none.
        int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x1000000 | 0x100
            : 0x800 | 0x80000 | (RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x8000 : 0x20000);
        int descriptor = OpenDescriptor(path, flags);
        return descriptor >= 0
            ? new FileStream(new SafeFileHandle(descriptor, ownsHandle: true), FileAccess.Read, bufferSize: 0)
            : throw new IOException(Marshal.GetLastPInvokeErrorMessage());
    }

    /// <summary>A device such as /dev/zero can be sought and has no end.</summary>
    private static bool IsRegular(FileStream stream)
    {
        if (!OperatingSystem.IsLinux())
        {
            return stream.CanSeek;
        }

        // struct statx is the same on every architecture. Its field stx_mode is at offset 28.
        Span<byte> status = stackalloc byte[256];
        return Statx((int)stream.SafeFileHandle.DangerousGetHandle(), "", 0x1000, 1, ref MemoryMarshal.GetReference(status)) == 0
            ? (MemoryMarshal.Read<ushort>(status[28..]) & 0xF000) == 0x8000
            : throw new IOException(Marshal.GetLastPInvokeErrorMessage());
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int descriptor, string path, int flags, uint mask, ref byte status);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int OpenDescriptor(string path, int flags);
}