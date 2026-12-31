using System.Collections.Immutable;

using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

using Notaro.Json;

using Proto = Notaro.Protocols.Provider.V1;

namespace Notaro.Providers;

/// <summary>Protobuf form of validation records, aligned with their JSON form.</summary>
internal static class RecordProto
{
    private const string Code = DiagnosticCodes.ProviderProtocol;

    public static Proto.ValidationRecord Write(ValidationRecord record)
    {
        switch (record)
        {
            case Attestation a:
                var attestation = new Proto.Attestation
                {
                    Validation = a.Validation.Value,
                    Fingerprint = a.Fingerprint.Value,
                    Attester = a.Attester,
                    ExecutedAt = Timestamp.FromDateTimeOffset(a.ExecutedAt),
                };
                foreach ((string name, ProviderProvenance provenance) in a.Providers)
                {
                    attestation.Providers.Add(name, new Proto.ProviderProvenance { Identity = provenance.Identity, Version = provenance.Version });
                }

                if (a.Data is { } data)
                {
                    attestation.Data = ByteString.CopyFrom(CanonicalJson.Serialize(data));
                }

                return new Proto.ValidationRecord { Attestation = attestation };
            case CompositeValidation c:
                return new Proto.ValidationRecord
                {
                    Composite = new Proto.CompositeValidation { Validation = c.Validation.Value, Fingerprint = c.Fingerprint.Value, Parts = { c.Parts.Select(WritePart) } },
                };
            default:
                throw new NotaroException(Code, "Unknown validation record kind.");
        }
    }

    public static ValidationRecord Read(Proto.ValidationRecord record) => record.RecordCase switch
    {
        Proto.ValidationRecord.RecordOneofCase.Attestation => ReadAttestation(record.Attestation),
        Proto.ValidationRecord.RecordOneofCase.Composite => new CompositeValidation
        {
            Validation = new ValidationIdentity(record.Composite.Validation),
            Fingerprint = new ValidationFingerprint(record.Composite.Fingerprint),
            Parts = [.. record.Composite.Parts.Select(ReadPart)],
        },
        _ => throw new NotaroException(Code, "Unknown validation record kind."),
    };

    public static Proto.ValidationPart WritePart(ValidationPart part)
    {
        var message = new Proto.ValidationPart
        {
            Validation = part.Validation.Value,
            WorkingDirectory = part.WorkingDirectory.Value,
            AttestationEnabled = part.AttestationEnabled,
        };
        if (part.Target is { } target)
        {
            message.Target = target.Value;
        }

        return message;
    }

    public static ValidationPart ReadPart(Proto.ValidationPart part) => new(
        new ValidationIdentity(part.Validation),
        part.HasTarget ? new PortablePath(part.Target) : null,
        new PortablePath(part.WorkingDirectory),
        part.HasAttestationEnabled ? part.AttestationEnabled : throw new NotaroException(Code, "'attestation_enabled' is missing."));

    private static Attestation ReadAttestation(Proto.Attestation a) => new()
    {
        Validation = new ValidationIdentity(a.Validation),
        Fingerprint = new ValidationFingerprint(a.Fingerprint),
        Attester = a.Attester,
        ExecutedAt = a.ExecutedAt?.ToDateTimeOffset() ?? throw new NotaroException(Code, "'executed_at' is missing."),
        Providers = a.Providers.ToImmutableSortedDictionary(static p => p.Key, static p => new ProviderProvenance(p.Value.Identity, p.Value.Version), StringComparer.Ordinal),
        Data = a.HasData ? CanonicalJson.Parse(a.Data.Span) : null,
    };
}