namespace Notaro;

/// <summary>Opaque, case-sensitive and stable name of a validation.</summary>
public sealed record ValidationIdentity
{
    public ValidationIdentity(string value)
    {
        if (string.IsNullOrEmpty(value) || HasLoneSurrogate(value))
        {
            throw new NotaroException(DiagnosticCodes.InvalidIdentity, "A validation identity must be nonempty, valid Unicode.");
        }

        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;

    private static bool HasLoneSurrogate(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsSurrogate(value[i]) && (i + 1 >= value.Length || !char.IsSurrogatePair(value[i], value[++i])))
            {
                return true;
            }
        }

        return false;
    }
}

/// <param name="Target">Optional filesystem target, relative to the workspace root.</param>
public sealed record Validation(ValidationIdentity Identity, PortablePath? Target = null);

public sealed record ValidationContext(PortablePath WorkingDirectory);

/// <summary>Digest of a validation identity and all of its named input contributions.</summary>
public sealed record ValidationFingerprint
{
    public ValidationFingerprint(string value)
    {
        if (value is not { Length: 64 } || value.AsSpan().ContainsAnyExcept("0123456789abcdef"))
        {
            throw new NotaroException(DiagnosticCodes.InvalidRecord, "A fingerprint must be 64 lowercase hexadecimal characters.");
        }

        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>Opaque observation token. Only the store that issued it can interpret it.</summary>
public sealed record StoreRevision(string Value);