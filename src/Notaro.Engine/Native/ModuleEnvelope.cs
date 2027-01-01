using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Invocations;
using Notaro.Json;

namespace Notaro.Native;

/// <summary>What the preparation of a test module hands to the process that takes its place.</summary>
/// <param name="Session">The folder of the invocation.</param>
/// <param name="TakesPart">False when the module only needs to be started.</param>
/// <param name="ReuseAllowed">False when the platform could not represent a reuse correctly.</param>
/// <param name="Diagnostics">What is known about the part before it starts.</param>
internal sealed record ModuleEnvelope(string Name, string StartupDirectory, string Session, SessionPart Part, bool TakesPart, bool Partial, bool EvidenceEligible, bool ReuseAllowed, bool AllowSkippedTests, ImmutableArray<Diagnostic> Diagnostics)
{
    private const string Code = DiagnosticCodes.InvocationProtocol;

    public string Write(string directory)
    {
        string path = Path.Combine(directory, $"module-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, new JsonObject
        {
            ["name"] = Name,
            ["startupDirectory"] = StartupDirectory,
            ["session"] = Session,
            ["part"] = NativeSession.WritePart(Part),
            ["takesPart"] = TakesPart,
            ["partial"] = Partial,
            ["evidenceEligible"] = EvidenceEligible,
            ["reuseAllowed"] = ReuseAllowed,
            ["allowSkippedTests"] = AllowSkippedTests,
            ["diagnostics"] = new JsonArray([.. Diagnostics.Select(NativeSession.WriteDiagnostic)]),
        }.ToJsonString());
        return path;
    }

    public static ModuleEnvelope Read(string path)
    {
        JsonElement json = CanonicalJson.Parse(File.ReadAllBytes(path));
        return new ModuleEnvelope(json.RequiredString("name", Code), json.RequiredString("startupDirectory", Code), json.RequiredString("session", Code), NativeSession.ReadPart(json.Required("part", Code)),
            json.RequiredBoolean("takesPart", Code), json.RequiredBoolean("partial", Code), json.RequiredBoolean("evidenceEligible", Code), json.RequiredBoolean("reuseAllowed", Code), json.RequiredBoolean("allowSkippedTests", Code),
            [.. json.RequiredArray("diagnostics", Code).Select(NativeSession.ReadDiagnostic)]);
    }
}