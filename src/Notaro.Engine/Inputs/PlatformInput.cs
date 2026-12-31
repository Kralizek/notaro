using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Inputs;

/// <summary>
/// Operating system and architecture, of the machine and of Notaro itself in case it is emulated. It says nothing about the
/// child process, the OS version or installed tools.
/// </summary>
internal sealed class PlatformInput : IInputProvider
{
    public Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
        => Task.FromResult(new FingerprintContribution(
            CanonicalJson.ToElement(new JsonObject
            {
                ["os"] = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux"
                    : throw new NotaroException(DiagnosticCodes.InputUnsupported, "This operating system is not supported."),
                ["osArchitecture"] = Name(RuntimeInformation.OSArchitecture),
                ["processArchitecture"] = Name(RuntimeInformation.ProcessArchitecture),
            }),
            new ProviderProvenance("platform", EngineVersion.Current)));

    private static string Name(Architecture architecture) => architecture.ToString().ToLowerInvariant();
}