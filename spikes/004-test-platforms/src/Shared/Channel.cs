// Spike-only transport: one JSON line request, one JSON line response, over a Unix domain socket.
// This is deliberately NOT a proposal for Notaro's IPC contract.
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Notaro.Spike;

internal static class Channel
{
    public const string EndpointVariable = "NOTARO_SPIKE_ENDPOINT";
    public const string PartVariable = "NOTARO_SPIKE_PART";

    public static string? Endpoint => Environment.GetEnvironmentVariable(EndpointVariable);

    /// <summary>Returns null when there is no parent or it cannot be reached: callers must then behave as if Notaro were absent.</summary>
    public static JsonObject? Send(JsonObject message) => Send(message, Endpoint, 10_000);

    public static bool CanConnect(string endpoint)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(endpoint));
            return true;
        }
        catch (SocketException) { return false; }
    }

    public static JsonObject? Send(JsonObject message, string? endpoint, int timeout)
    {
        if (string.IsNullOrEmpty(endpoint)) return null;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
            {
                ReceiveTimeout = timeout,
                SendTimeout = timeout,
            };
            socket.Connect(new UnixDomainSocketEndPoint(endpoint));
            using var stream = new NetworkStream(socket);
            byte[] request = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
            stream.Write(request, 0, request.Length);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? line = reader.ReadLine();
            return line is null ? null : JsonNode.Parse(line) as JsonObject;
        }
        catch (Exception e) when (e is IOException or SocketException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
