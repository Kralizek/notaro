using System.Buffers.Text;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Storage;

/// <summary>
/// Self-contained observation: the store, the fingerprint and the event IDs that were visible. No mapping of issued tokens
/// is kept, so a token works across processes.
/// </summary>
internal static class RevisionToken
{
    private const string Code = DiagnosticCodes.StoreRevisionInvalid;

    public static StoreRevision Issue(string storeId, StoreEnvelope envelope) => new(Base64Url.EncodeToString(CanonicalJson.Serialize(new JsonObject
    {
        ["version"] = 1,
        ["store"] = storeId,
        ["fingerprint"] = envelope.Fingerprint.Value,
        ["events"] = new JsonArray([.. envelope.Events.Keys.Select(static id => JsonValue.Create(id))]),
    })));

    public static IReadOnlyCollection<string> Resolve(string storeId, ValidationFingerprint fingerprint, StoreRevision revision)
    {
        try
        {
            var json = CanonicalJson.Parse(Base64Url.DecodeFromChars(revision.Value));
            json.RequireVersion(1, Code);
            if (json.RequiredString("store", Code) != storeId || json.RequiredString("fingerprint", Code) != fingerprint.Value)
            {
                throw new NotaroException(Code, "It was issued for another store or fingerprint.");
            }

            return [.. json.RequiredArray("events", Code).Select(static e => e.GetString()!).Distinct()];
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or NotaroException)
        {
            throw new NotaroException(Code, $"The store revision is not usable. {e.Message}", e);
        }
    }
}