using System.Security.Cryptography;
using System.Text.Json;

namespace Notaro.Build;

/// <summary>The settings of a VSTest run that select tests or are part of its identity: as described, or as the logger found them on the command line of VSTest.</summary>
/// <param name="RunSettings">The digest of the file, or null without one.</param>
/// <param name="Inline">The settings behind "--", one per line. VSTest's task splits them at semicolons, with SDK 11 also at line ends, and drops empty ones.</param>
/// <param name="Selects">True when a filter or an option lists or selects tests.</param>
internal sealed record StartedSettings(string? RunSettings, string Inline, bool Selects)
{
    public static StartedSettings Describe(string? runSettingsFile, string inline, bool selects)
        => new(runSettingsFile is null ? null : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(runSettingsFile))), Normalize(inline), selects);

    /// <returns>Null when the logger left nothing that can be read. Then nothing is proven.</returns>
    public static StartedSettings? Read(string path)
    {
        try
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement started = json.RootElement.GetProperty("started");
            return new StartedSettings(started.GetProperty("runSettings").GetString(), Normalize(started.GetProperty("inline").GetString()!), started.GetProperty("selects").GetBoolean());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Normalize(string inline) => string.Join('\n', inline.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}