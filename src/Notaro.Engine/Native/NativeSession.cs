using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Inputs;
using Notaro.Invocations;
using Notaro.Json;

namespace Notaro.Native;

/// <param name="Key">Names the part within its invocation, for processes that do not share memory.</param>
/// <param name="PartId">The occurrence that was declared.</param>
/// <param name="Captured">What a standalone run observed before the build, or why that failed. A coordinator keeps its own observation.</param>
/// <param name="Reuse">The decision to expect. Only the start of the part decides.</param>
internal sealed record SessionPart(string Key, string PartId, ValidationPart Part, CaptureResult? Captured, bool Reuse);

/// <summary>
/// What the entry of a native invocation established before anything was built, for the processes that run the parts later.
/// It lives in a folder that only the current user can enter.
/// </summary>
/// <param name="Entry">The solution or project that the command names.</param>
/// <param name="Obstacle">Why there can be no evidence, or null.</param>
/// <param name="PlanObstacle">Why the decisions of all parts are not known in advance, or null.</param>
internal sealed record NativeSession(string Entry, string StartupDirectory, Diagnostic? Obstacle, Diagnostic? PlanObstacle, ImmutableArray<SessionPart> Parts)
{
    private const string Code = DiagnosticCodes.InvocationProtocol, Prefix = "session-", Unnamed = "unnamed-";
    private const int Version = 2;
    private static readonly TimeSpan s_abandoned = TimeSpan.FromDays(1);

    private static string Home
    {
        get
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            return data.Length > 0 ? Path.Combine(data, "notaro", "sessions") : throw new IOException("The user has no folder for local application data.");
        }
    }

    public SessionPart? Find(string key) => Parts.FirstOrDefault(p => p.Key == key);

    /// <param name="name">Null when nobody can know whom it belongs to. It gets a new, unique name.</param>
    public static string CreateDirectory(string? name = null)
    {
        CreatePrivate(Home);
        foreach (string old in Directory.GetDirectories(Home).Where(static d => Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow - s_abandoned))
        {
            Delete(old);
        }

        return CreatePrivate(PathOf(name ?? Unnamed + Guid.NewGuid().ToString("N")));
    }

    /// <summary>The folder may not exist.</summary>
    public static string PathOf(string name) => Path.Combine(Home, string.Concat(name.Select(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')));

    public static void Delete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another process is using or deleting it. It expires.
        }
    }

    public void Write(string directory)
    {
        var json = new JsonObject
        {
            ["version"] = Version,
            ["entry"] = Entry,
            ["startupDirectory"] = StartupDirectory,
            ["obstacle"] = Obstacle is null ? null : WriteDiagnostic(Obstacle),
            ["planObstacle"] = PlanObstacle is null ? null : WriteDiagnostic(PlanObstacle),
            ["parts"] = new JsonArray([.. Parts.Select(WritePart)]),
        };
        string path = Path.Combine(directory, $"{Prefix}{Guid.NewGuid():N}");
        File.WriteAllText(path + ".tmp", json.ToJsonString());
        File.Move(path + ".tmp", path + ".json");
    }

    /// <summary>Several entries share a folder when one command contains several of them.</summary>
    public static ImmutableArray<NativeSession> ReadAll(string directory)
        => Directory.Exists(directory) ? [.. Directory.GetFiles(directory, Prefix + "*.json").Select(static f => Read(File.ReadAllText(f)))] : [];

    /// <summary>What was established since then for commands that could not be named. It explains, but proves nothing about any of them.</summary>
    public static IEnumerable<NativeSession> ReadUnnamed(DateTime sinceUtc)
        => Directory.Exists(Home) ? Directory.GetDirectories(Home, Unnamed + "*").Where(d => Directory.GetLastWriteTimeUtc(d) >= sinceUtc).SelectMany(static d => ReadAll(d)) : [];

    public static JsonNode WritePart(SessionPart part) => new JsonObject
    {
        ["key"] = part.Key,
        ["partId"] = part.PartId,
        ["part"] = RecordJson.WriteParts([part.Part])[0]!.DeepClone(),
        ["reuse"] = part.Reuse,
        ["captured"] = part.Captured?.Observation is { } captured ? new JsonObject { ["fingerprint"] = captured.Fingerprint.Value, ["providers"] = RecordJson.WriteProviders(captured.Providers) } : null,
        ["failure"] = part.Captured?.Failure is { } failure ? new JsonObject { ["code"] = failure.Code, ["message"] = failure.Message } : null,
    };

    public static SessionPart ReadPart(JsonElement json) => new(json.RequiredString("key", Code), json.RequiredString("partId", Code), RecordJson.ReadPart(json.Required("part", Code)), ReadCaptured(json), json.RequiredBoolean("reuse", Code));

    public static JsonObject WriteDiagnostic(Diagnostic diagnostic) => new() { ["code"] = diagnostic.Code, ["severity"] = InvocationReport.Name(diagnostic.Severity), ["message"] = diagnostic.Message };

    public static Diagnostic ReadDiagnostic(JsonElement json) => new(json.RequiredString("code", Code), json.RequiredString("severity", Code) switch
    {
        "info" => DiagnosticSeverity.Info,
        "warning" => DiagnosticSeverity.Warning,
        _ => DiagnosticSeverity.Error,
    }, json.RequiredString("message", Code));

    private static CaptureResult? ReadCaptured(JsonElement json)
        => json.Optional("captured") is { ValueKind: JsonValueKind.Object } captured
            ? new CaptureResult(new InputObservation(new ValidationFingerprint(captured.RequiredString("fingerprint", Code)), RecordJson.ReadProviders(captured.Required("providers", Code))), null)
            : json.Optional("failure") is { ValueKind: JsonValueKind.Object } failure
                ? new CaptureResult(null, new NotaroException(failure.RequiredString("code", Code), failure.RequiredString("message", Code)))
                : null;

    private static Diagnostic? ReadOptionalDiagnostic(JsonElement json, string name) => json.Optional(name) is { ValueKind: JsonValueKind.Object } diagnostic ? ReadDiagnostic(diagnostic) : null;

    private static NativeSession Read(string text)
    {
        JsonElement json = CanonicalJson.Parse(Encoding.UTF8.GetBytes(text));
        if (json.Required("version", Code) is not { ValueKind: JsonValueKind.Number } version || !version.TryGetInt32(out int number) || number != Version)
        {
            // Only these packages write it.
            throw new NotaroException(Code, "The Notaro packages of this build have different versions. Use the same version for all of them.");
        }

        return new NativeSession(json.RequiredString("entry", Code), json.RequiredString("startupDirectory", Code), ReadOptionalDiagnostic(json, "obstacle"), ReadOptionalDiagnostic(json, "planObstacle"),
            [.. json.RequiredArray("parts", Code).Select(ReadPart)]);
    }

    private static string CreatePrivate(string directory) => OperatingSystem.IsWindows()
        ? Directory.CreateDirectory(directory).FullName
        : Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
}