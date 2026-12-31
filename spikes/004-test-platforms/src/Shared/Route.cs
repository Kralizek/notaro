// Where a participant's messages go. A parent endpoint always wins, even when the parent does not answer: a wrapped run must
// never start a second engine. Without a parent, the repository's setting selects a standalone host, or nothing at all.
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace Notaro.Spike;

internal sealed class Route
{
    public const string Variable = "NOTARO_SPIKE_ROUTE";
    private readonly string _text, _mode = "", _root = "", _state = "", _coordinator = "";

    /// <param name="text">"mode|workspace root|state folder|coordinator path", empty when standalone is not enabled.</param>
    public Route(string? text)
    {
        _text = text ?? "";
        Delegated = !string.IsNullOrEmpty(Channel.Endpoint);
        string[] f = _text.Split('|');
        if (f.Length == 4) (_mode, _root, _state, _coordinator) = (f[0], Path.GetFullPath(f[1]), Path.GetFullPath(f[2]), f[3]);
    }

    public static Route Decode(string? hex) => new(string.IsNullOrEmpty(hex) ? "" : Encoding.UTF8.GetString(Convert.FromHexString(hex)));
    public string Encode() => Convert.ToHexString(Encoding.UTF8.GetBytes(_text));

    public bool Delegated { get; }
    public bool Standalone => !Delegated && _mode is ("inproc" or "local");
    public string State => _state;
    public string? Error { get; private set; }

    /// <summary>Null means no usable answer; callers must then run the tests and claim nothing.</summary>
    public JsonObject? Send(JsonObject message)
    {
        try
        {
            if (Delegated) return Channel.Send(message) ?? Fail("the parent coordinator did not answer");
            if (!Standalone) return null;
            message["owner"] = Environment.ProcessId;
            if (_mode == "inproc") return new LocalEngine(_root, _state, "in-process").Handle(message);
            string endpoint = LocalEndpoint(_state);
            if ((string)message["type"]! is "peek" or "begin") EnsureStarted(endpoint);
            return Channel.Send(message, endpoint, 3_000) ?? Fail("the local coordinator did not answer");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Fail(e.Message);
        }
    }

    private JsonObject? Fail(string why) { Error = why; return null; }

    public static string LocalEndpoint(string state) =>
        Path.Combine(Path.GetTempPath(), "notaro-spike-local-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state)))[..12] + ".sock");

    // No invocation identity reaches every MSBuild node, so the coordinator is found by workspace, not by invocation.
    private void EnsureStarted(string endpoint)
    {
        if (Channel.CanConnect(endpoint)) return;
        if (!File.Exists(_coordinator)) throw new IOException("local coordinator not found");
        long deadline = Environment.TickCount64 + 10_000;
        using FileStream _ = Lock(endpoint + ".lock", deadline);
        if (Channel.CanConnect(endpoint)) return;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            // Inherited handles would keep the caller's output pipe open for as long as the coordinator lives.
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string a in (string[])["exec", _coordinator, "serve", "--state", _state, "--root", _root, "--endpoint", endpoint]) start.ArgumentList.Add(a);
        using Process process = Process.Start(start)!;
        while (!Channel.CanConnect(endpoint))
        {
            if (process.HasExited || Environment.TickCount64 > deadline) throw new IOException("the local coordinator did not start");
            Thread.Sleep(20);
        }
    }

    private static FileStream Lock(string path, long deadline)
    {
        while (true)
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (Environment.TickCount64 < deadline) { Thread.Sleep(20); }
    }
}
