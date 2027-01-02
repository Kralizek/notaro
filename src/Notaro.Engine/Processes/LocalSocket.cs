using System.Collections.Concurrent;
using System.Net.Sockets;

using Grpc.Net.Client;

namespace Notaro.Processes;

/// <summary>Private endpoint of one invocation: a Unix domain socket in a folder that only the current user can enter.</summary>
internal sealed class LocalSocket : IDisposable
{
    private const string Scheme = "unix:";
    private static readonly ConcurrentDictionary<string, bool> s_active = new(StringComparer.Ordinal);
    private readonly string _directory;

    public LocalSocket(string purpose)
    {
        // Created with mode 0700 on Unix. On Windows the user's temporary folder is private already.
        _directory = Directory.CreateTempSubdirectory($"notaro-{purpose}-").FullName;
        s_active[_directory] = true;
        SocketPath = Path.Combine(_directory, "s");
    }

    /// <summary>Of all endpoints of this process. The temporary folder can be inside a workspace.</summary>
    public static IEnumerable<string> ActiveDirectories => s_active.Keys;

    public string SocketPath { get; }

    public string DirectoryPath => _directory;

    public string Descriptor => Scheme + SocketPath;

    public static GrpcChannel Connect(string descriptor, TimeSpan? timeout = null)
    {
        if (!descriptor.StartsWith(Scheme, StringComparison.Ordinal))
        {
            throw new NotaroException(DiagnosticCodes.ProviderProtocol, "The endpoint uses an unsupported transport.");
        }

        var endpoint = new UnixDomainSocketEndPoint(descriptor[Scheme.Length..]);
        return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectTimeout = timeout ?? TimeSpan.FromSeconds(10),
                ConnectCallback = async (_, cancellationToken) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            },
            DisposeHttpClient = true,
            MaxReceiveMessageSize = null,
            MaxSendMessageSize = null,
        });
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
            _ = s_active.TryRemove(_directory, out _);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A dying process may still hold the socket on Windows. The folder is private and temporary.
        }
    }
}