using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Notaro.Build;

/// <summary>
/// The processes at the other end of this one's local connections, and their exact arguments. The system vouches for both.
/// An MSBuild server finds the command that it works for this way. Whatever cannot be read is left out: then nothing is proven.
/// </summary>
internal static partial class ClientProcesses
{
    public static IEnumerable<int> Find()
        => OperatingSystem.IsWindows() ? Windows.FindPipeClients()
            : OperatingSystem.IsLinux() ? FindSocketPeers("/proc/self/fd", GetLinuxPeer)
            : OperatingSystem.IsMacOS() ? FindSocketPeers("/dev/fd", GetMacPeer)
            : [];

    /// <returns>The first one is the executable. Null when they cannot be read.</returns>
    public static string[]? ReadArguments(int process)
        => OperatingSystem.IsWindows() ? Windows.ReadArguments(process)
            : OperatingSystem.IsLinux() ? File.ReadAllText($"/proc/{process}/cmdline").TrimEnd('\0').Split('\0')
            : OperatingSystem.IsMacOS() ? ReadMacArguments(process)
            : null;

    private static IEnumerable<int> FindSocketPeers(string descriptors, Func<int, int> getPeer)
        => from file in Directory.GetFileSystemEntries(descriptors)
           let peer = getPeer(int.Parse(Path.GetFileName(file), CultureInfo.InvariantCulture))
           where peer > 0
           select peer;

    /// <summary>Zero when the descriptor is no such socket.</summary>
    private static int GetLinuxPeer(int descriptor)
    {
        // SOL_SOCKET, SO_PEERCRED. struct ucred: process, user and group.
        Span<int> credentials = stackalloc int[3];
        int size = credentials.Length * sizeof(int);
        return GetOption(descriptor, 1, 17, ref MemoryMarshal.GetReference(credentials), ref size) == 0 ? credentials[0] : 0;
    }

    private static int GetMacPeer(int descriptor)
    {
        // SOL_LOCAL, LOCAL_PEERPID
        int process = 0, size = sizeof(int);
        return GetOption(descriptor, 0, 2, ref process, ref size) == 0 ? process : 0;
    }

    private static string[]? ReadMacArguments(int process)
    {
        // CTL_KERN, KERN_PROCARGS2. The result: their number, the path of the executable, padding, then the arguments.
        int[] name = [1, 49, process];
        nint size = 1 << 20;
        byte[] buffer = new byte[size];
        if (GetSystemValue(name, name.Length, buffer, ref size, 0, 0) != 0 || size <= sizeof(int))
        {
            return null;
        }

        int count = MemoryMarshal.Read<int>(buffer);
        ReadOnlySpan<byte> rest = buffer.AsSpan(sizeof(int), (int)size - sizeof(int));
        rest = rest[Math.Max(rest.IndexOf((byte)0), 0)..].TrimStart((byte)0);
        var arguments = new List<string>();
        while (arguments.Count < count && rest.IndexOf((byte)0) is >= 0 and var end)
        {
            arguments.Add(Encoding.UTF8.GetString(rest[..end]));
            rest = rest[(end + 1)..];
        }

        return arguments.Count == count ? [.. arguments] : null;
    }

    [LibraryImport("libc", EntryPoint = "getsockopt")]
    private static partial int GetOption(int descriptor, int level, int option, ref int value, ref int size);

    [LibraryImport("libc", EntryPoint = "sysctl")]
    private static partial int GetSystemValue(int[] name, int length, byte[] value, ref nint size, nint newValue, nint newSize);

    private static partial class Windows
    {
        private const int HandleInformation = 51, CommandLineInformation = 60, QueryLimitedInformation = 0x1000;
        private static readonly TimeSpan s_patience = TimeSpan.FromMilliseconds(500);

        public static IEnumerable<int> FindPipeClients()
        {
            nint[] handles = GetHandles();
            List<int> clients = [];
            for (int next = 0; next < handles.Length;)
            {
                // A question about a synchronous pipe waits until somebody has finished reading from it, maybe for ever. MSBuild's
                // pipes are asynchronous, so a handle that does not answer is none of them, and the search continues behind it.
                var search = new Search(handles, next);
                next = search.Run();
                clients.AddRange(search.Clients);
            }

            return clients;
        }

        private sealed class Search(nint[] handles, int start)
        {
            private readonly Lock _lock = new();
            private readonly List<int> _clients = [];
            private int _position = start;
            private bool _abandoned;

            public IReadOnlyList<int> Clients => _clients;

            /// <returns>Where to continue. Afterwards, nothing changes the clients any more.</returns>
            public int Run()
            {
                var thread = new Thread(Examine) { IsBackground = true };
                thread.Start();
                for (int seen = -1; !thread.Join(s_patience);)
                {
                    lock (_lock)
                    {
                        if (_position == seen)
                        {
                            _abandoned = true;
                            return _position + 1;
                        }

                        seen = _position;
                    }
                }

                return handles.Length;
            }

            private void Examine()
            {
                for (int i = _position; i < handles.Length; i++)
                {
                    bool found = GetClient(handles[i], out uint client);
                    lock (_lock)
                    {
                        if (_abandoned)
                        {
                            return;
                        }

                        if (found)
                        {
                            _clients.Add((int)client);
                        }

                        _position = i + 1;
                    }
                }
            }
        }

        public static string[]? ReadArguments(int process)
        {
            nint handle = OpenProcess(QueryLimitedInformation, false, process);
            if (handle == 0)
            {
                return null;
            }

            try
            {
                // UNICODE_STRING: length in bytes, capacity, and a pointer to the text behind it.
                nint text = Query(handle, CommandLineInformation);
                try
                {
                    return text == 0 ? null : Split(Marshal.PtrToStringUni(Marshal.ReadIntPtr(text, nint.Size), (ushort)Marshal.ReadInt16(text) / sizeof(char)));
                }
                finally
                {
                    Marshal.FreeHGlobal(text);
                }
            }
            finally
            {
                _ = CloseHandle(handle);
            }
        }

        private static string[]? Split(string commandLine)
        {
            nint list = SplitCommandLine(commandLine, out int count);
            if (list == 0)
            {
                return null;
            }

            try
            {
                return [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * nint.Size))!)];
            }
            finally
            {
                _ = LocalFree(list);
            }
        }

        private static nint[] GetHandles()
        {
            // PROCESS_HANDLE_SNAPSHOT_INFORMATION: two pointer-sized numbers, then 40 bytes per handle that start with its value.
            nint snapshot = Query(-1, HandleInformation);
            try
            {
                return snapshot == 0 ? [] : [.. Enumerable.Range(0, (int)Marshal.ReadIntPtr(snapshot)).Select(i => Marshal.ReadIntPtr(snapshot, (2 * nint.Size) + (i * ((3 * nint.Size) + 16))))];
            }
            finally
            {
                Marshal.FreeHGlobal(snapshot);
            }
        }

        /// <returns>Memory that the caller frees, or zero.</returns>
        private static nint Query(nint process, int kind)
        {
            const int TooSmall = unchecked((int)0xC0000004), Overflow = unchecked((int)0x80000005), NoSpace = unchecked((int)0xC0000023);
            for (int size = 1 << 14; size <= 1 << 24; size *= 2)
            {
                nint buffer = Marshal.AllocHGlobal(size);
                int status = QueryProcess(process, kind, buffer, size, out _);
                if (status == 0)
                {
                    return buffer;
                }

                Marshal.FreeHGlobal(buffer);
                if (status is not (TooSmall or Overflow or NoSpace))
                {
                    return 0;
                }
            }

            return 0;
        }

        [LibraryImport("ntdll.dll", EntryPoint = "NtQueryInformationProcess")]
        private static partial int QueryProcess(nint process, int kind, nint buffer, int size, out int needed);

        [LibraryImport("kernel32.dll", EntryPoint = "GetNamedPipeClientProcessId")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetClient(nint pipe, out uint client);

        [LibraryImport("kernel32.dll")]
        private static partial nint OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int process);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CloseHandle(nint handle);

        [LibraryImport("kernel32.dll")]
        private static partial nint LocalFree(nint memory);

        [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint SplitCommandLine(string commandLine, out int count);
    }
}