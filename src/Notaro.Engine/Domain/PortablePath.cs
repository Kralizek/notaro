namespace Notaro;

/// <summary>A normalized path relative to the workspace root, with "/" separators. The root itself is ".".</summary>
public sealed record PortablePath
{
    public static PortablePath Root { get; } = new(".");

    public PortablePath(string value)
    {
        if (!IsValid(value))
        {
            throw new NotaroException(DiagnosticCodes.InvalidPath, "A portable path must be relative, normalized, slash-separated and inside the workspace.");
        }

        Value = value;
    }

    public string Value { get; }

    /// <summary>Converts a physical path. Fails when it is outside <paramref name="root"/>.</summary>
    public static PortablePath FromPhysical(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        if (Path.DirectorySeparatorChar != '/')
        {
            relative = relative.Replace(Path.DirectorySeparatorChar, '/');
        }

        return new PortablePath(relative);
    }

    public string ToPhysical(string root) => Value == "." ? root : Path.Combine(root, Value.Replace('/', Path.DirectorySeparatorChar));

    public override string ToString() => Value;

    private static bool IsValid(string value)
    {
        if (value == ".")
        {
            return true;
        }

        // A drive prefix would escape the root on Windows, so it is rejected on every platform.
        if (string.IsNullOrEmpty(value) || (value.Length > 1 && value[1] == ':' && char.IsAsciiLetter(value[0])))
        {
            return false;
        }

        foreach (string segment in value.Split('/'))
        {
            if (segment is "" or "." or ".." || segment.AsSpan().ContainsAny('\\', '\0'))
            {
                return false;
            }
        }

        return true;
    }
}