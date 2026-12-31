using System.Reflection;

namespace Notaro;

public static class EngineVersion
{
    /// <summary>The release version, without build metadata.</summary>
    public static string Current { get; } =
        (typeof(EngineVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];
}