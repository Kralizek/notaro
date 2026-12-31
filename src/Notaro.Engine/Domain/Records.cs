using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro;

/// <summary>Who computed a contribution. Informational: a version change alone never changes a fingerprint.</summary>
public sealed record ProviderProvenance(string Identity, string Version);

/// <param name="Value">Any JSON value, including an explicit null.</param>
public sealed record FingerprintContribution(JsonElement Value, ProviderProvenance Provenance);

/// <summary>Immutable evidence of one definitive successful execution.</summary>
public sealed record Attestation
{
    public required ValidationIdentity Validation { get; init; }
    public required ValidationFingerprint Fingerprint { get; init; }
    public required string Attester { get; init; }
    public required DateTimeOffset ExecutedAt { get; init; }
    public required ImmutableSortedDictionary<string, ProviderProvenance> Providers { get; init; }

    /// <summary>Opaque integration data.</summary>
    public JsonElement? Data { get; init; }
}

/// <summary>One constituent of a composition.</summary>
/// <param name="AttestationEnabled">False when the part opted out. It then prevents full verification.</param>
public sealed record ValidationPart(ValidationIdentity Validation, PortablePath? Target, PortablePath WorkingDirectory, bool AttestationEnabled);

/// <summary>The complete structure of a validation. It is never positive evidence by itself.</summary>
public sealed record CompositeValidation
{
    private readonly ImmutableArray<ValidationPart> _parts;

    public required ValidationIdentity Validation { get; init; }
    public required ValidationFingerprint Fingerprint { get; init; }

    /// <summary>Always sorted by identity.</summary>
    public required ImmutableArray<ValidationPart> Parts
    {
        get => _parts;
        init
        {
            _parts = Normalize(value);
            StructureDigest = CanonicalJson.Digest(RecordJson.WriteParts(_parts));
        }
    }

    /// <summary>Order-independent digest of the complete part descriptors.</summary>
    public string StructureDigest { get; private init; } = "";

    private static ImmutableArray<ValidationPart> Normalize(ImmutableArray<ValidationPart> parts)
    {
        if (parts.IsDefaultOrEmpty)
        {
            throw new NotaroException(DiagnosticCodes.InvalidRecord, "A composition must have at least one part.");
        }

        ImmutableArray<ValidationPart> sorted = parts.Sort(static (a, b) => string.CompareOrdinal(a.Validation.Value, b.Validation.Value));
        for (int i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].Validation == sorted[i - 1].Validation)
            {
                throw new NotaroException(DiagnosticCodes.InvalidRecord, "A composition contains the same validation twice.");
            }
        }

        return sorted;
    }
}

public union ValidationRecord(Attestation, CompositeValidation)
{
    public ValidationFingerprint Fingerprint => this switch
    {
        Attestation a => a.Fingerprint,
        CompositeValidation c => c.Fingerprint,
    };

    public ValidationIdentity Validation => this switch
    {
        Attestation a => a.Validation,
        CompositeValidation c => c.Validation,
    };
}