using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Inputs;
using Notaro.Json;

namespace Notaro.Native;

/// <param name="Key">Names the part within its invocation, for processes that do not share memory.</param>
/// <param name="PartId">The occurrence that was declared.</param>
/// <param name="Captured">What a standalone run observed before the build. A coordinator keeps its own observation.</param>
/// <param name="Reuse">The decision to expect. Only the start of the part decides.</param>
internal sealed record SessionPart(string Key, string PartId, ValidationPart Part, InputObservation? Captured, bool Reuse);

/// <summary>
/// What the entry of a native invocation established before anything was built, for the processes that run the parts later.
/// It lives in a folder that only the current user can enter.
/// </summary>
/// <param name="Entry">The solution or project that the command names.</param>
/// <param name="Obstacle">Why there can be no evidence, or null.</param>
/// <param name="PlanObstacle">Why the decisions of all parts are not known in advance, or null.</param>
internal sealed record NativeSession(string Entry, string StartupDirectory, string? Obstacle, string? PlanObstacle, ImmutableArray<SessionPart> Parts)
{
    private const string Code = DiagnosticCodes.InvocationProtocol, Prefix = "session-";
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

    /// <param name="name">Null for a new, unique name.</param>
    public static string CreateDirectory(string? name = null)
    {
        CreatePrivate(Home);
        foreach (string old in Directory.GetDirectories(Home).Where(static d => Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow - s_abandoned))
        {
            Delete(old);
        }

        return CreatePrivate(PathOf(name ?? Guid.NewGuid().ToString("N")));
    }

    /// <summary>The folders of all invocations that still exist.</summary>
    public static string[] GetDirectories() => Directory.Exists(Home) ? Directory.GetDirectories(Home) : [];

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
            ["version"] = 1,
            ["entry"] = Entry,
            ["startupDirectory"] = StartupDirectory,
            ["obstacle"] = Obstacle,
            ["planObstacle"] = PlanObstacle,
            ["parts"] = new JsonArray([.. Parts.Select(WritePart)]),
        };
        string path = Path.Combine(directory, $"{Prefix}{Guid.NewGuid():N}");
        File.WriteAllText(path + ".tmp", json.ToJsonString());
        File.Move(path + ".tmp", path + ".json");
    }

    /// <summary>Several entries share a folder when one command contains several of them.</summary>
    public static ImmutableArray<NativeSession> ReadAll(string directory)
        => Directory.Exists(directory) ? [.. Directory.GetFiles(directory, Prefix + "*.json").Select(static f => Read(File.ReadAllText(f)))] : [];

    public static JsonNode WritePart(SessionPart part) => new JsonObject
    {
        ["key"] = part.Key,
        ["partId"] = part.PartId,
        ["part"] = RecordJson.WriteParts([part.Part])[0]!.DeepClone(),
        ["reuse"] = part.Reuse,
        ["captured"] = part.Captured is { } captured ? new JsonObject { ["fingerprint"] = captured.Fingerprint.Value, ["providers"] = RecordJson.WriteProviders(captured.Providers) } : null,
    };

    public static SessionPart ReadPart(JsonElement json) => new(json.RequiredString("key", Code), json.RequiredString("partId", Code), RecordJson.ReadPart(json.Required("part", Code)),
        json.Optional("captured") is { ValueKind: JsonValueKind.Object } captured
            ? new InputObservation(new ValidationFingerprint(captured.RequiredString("fingerprint", Code)), RecordJson.ReadProviders(captured.Required("providers", Code))) : null,
        json.RequiredBoolean("reuse", Code));

    private static NativeSession Read(string text)
    {
        JsonElement json = CanonicalJson.Parse(Encoding.UTF8.GetBytes(text));
        json.RequireVersion(1, Code);
        return new NativeSession(json.RequiredString("entry", Code), json.RequiredString("startupDirectory", Code), json.OptionalString("obstacle", Code), json.OptionalString("planObstacle", Code),
            [.. json.RequiredArray("parts", Code).Select(ReadPart)]);
    }

    private static string CreatePrivate(string directory) => OperatingSystem.IsWindows()
        ? Directory.CreateDirectory(directory).FullName
        : Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
}