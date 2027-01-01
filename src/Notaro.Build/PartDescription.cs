using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Microsoft.Build.Framework;

using Notaro.Configuration;
using Notaro.Json;

namespace Notaro.Build;

/// <summary>One test project for one target framework, as Notaro.Describe.targets describes it.</summary>
internal sealed partial class PartDescription(ITaskItem item, IReadOnlyDictionary<string, string> globalProperties)
{
    // What the SDK and MSBuild add on their own, and what is described separately. Every other property that was given on the
    // command line may change what is built, so it is part of the identity.
    private static readonly HashSet<string> s_knownProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "Configuration", "Platform", "TargetFramework", "RuntimeIdentifier", "BuildingSolutionFile", "CurrentSolutionConfigurationContents", "SolutionDir", "SolutionExt", "SolutionFileName", "SolutionName",
        "SolutionPath", "NuGetInteractive", "MSBuildExtensionsPath", "CustomAfterMicrosoftCommonTargets", "CustomAfterMicrosoftCommonCrossTargetingTargets", "NotaroAttestationEnabled", "NotaroAllowSkippedTests",
        "NotaroBuildTasks", "RunSettingsFilePath", "TestingPlatformCommandLineArguments",
    };

    // VSTest options that neither select tests nor change their verdict, or that are examined below.
    private static readonly HashSet<string> s_knownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "VSTestNoBuild", "VSTestNoLogo", "VSTestVerbosity", "VSTestSessionCorrelationId", "VSTestArtifactsProcessingMode", "VSTestResultsDirectory", "VSTestLogger", "VSTestUseMSBuildOutput", "VSTestDiag",
        "VSTestCollect", "VSTestBlame", "VSTestBlameCrash", "VSTestBlameCrashDumpType", "VSTestBlameCrashCollectAlways", "VSTestBlameHang", "VSTestBlameHangDumpType", "VSTestBlameHangTimeout",
        "VSTestSetting", "VSTestCLIRunSettings", "VSTestTestCaseFilter", "VSTestListTests",
    };

    public string Project { get; } = PhysicalPath.Resolve(item.GetMetadata("Project"));

    public string Framework => item.GetMetadata("Framework");

    public bool IsTest => item.GetMetadata("TestPlatform") != "none";

    public bool IsMtp => item.GetMetadata("TestPlatform") == "mtp";

    public bool IsInstrumented => IsTrue("Instrumented");

    public bool AllowSkippedTests => IsTrue("AllowSkippedTests");

    public bool AttestationEnabled => !item.GetMetadata("AttestationEnabled").Equals("false", StringComparison.OrdinalIgnoreCase);

    public string PlatformArguments => item.GetMetadata("PlatformArguments");

    /// <summary>SDK 10 judges each MTP module, SDK 11 the whole run.</summary>
    public bool HasWholeRunVerdict => IsMtp && int.TryParse(item.GetMetadata("SdkVersion").Split('.')[0], out int major) && major >= 11;

    public string Name => $"{Path.GetFileNameWithoutExtension(Project)} [{Framework}]";

    public string Key => string.Join('|', Project, Framework, item.GetMetadata("Configuration"), item.GetMetadata("Platform"), item.GetMetadata("RuntimeIdentifier"));

    /// <summary>Fails for a project outside the workspace.</summary>
    public ValidationPart ToPart(string root)
    {
        PortablePath project = PortablePath.FromPhysical(root, Project);
        var given = new JsonObject(globalProperties.Where(static p => !s_knownProperties.Contains(p.Key) && !p.Key.StartsWith("VSTest", StringComparison.OrdinalIgnoreCase) && !p.Key.StartsWith('_'))
            .Select(static p => KeyValuePair.Create<string, JsonNode?>(p.Key.ToUpperInvariant(), p.Value)));
        string settings = CanonicalJson.Digest(new JsonObject
        {
            ["runtimeIdentifier"] = item.GetMetadata("RuntimeIdentifier"),
            ["allowSkippedTests"] = AllowSkippedTests,
            ["runSettings"] = RunSettingsFile is { } file ? Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) : null,
            ["inlineRunSettings"] = item.GetMetadata("InlineRunSettings"),
            ["platformArguments"] = PlatformArguments,
            ["properties"] = given,
        });
        string identity = $"{item.GetMetadata("TestPlatform")}:{project.Value};framework={Framework};configuration={item.GetMetadata("Configuration")};platform={item.GetMetadata("Platform")};sdk={item.GetMetadata("SdkVersion")};settings={settings}";
        return new ValidationPart(new ValidationIdentity(identity), project, PortablePath.FromPhysical(root, Path.GetDirectoryName(Project)!), AttestationEnabled);
    }

    /// <summary>Why this run may cover less than all tests of the project, or null. Unknown options count as such.</summary>
    public string? GetPartialReason()
    {
        if (IsMtp)
        {
            return SelectingArgument().Match(PlatformArguments) is { Success: true } argument ? argument.Value : null;
        }

        return globalProperties.FirstOrDefault(static p => p.Key.StartsWith("VSTest", StringComparison.OrdinalIgnoreCase) && p.Value.Length > 0 && !s_knownOptions.Contains(p.Key)).Key is { } option ? option
            : item.GetMetadata("Filter").Length > 0 ? "--filter"
            : item.GetMetadata("ListTests") is not ("" or "false") ? "--list-tests"
            : SelectingSetting().IsMatch(item.GetMetadata("InlineRunSettings")) ? "a filter in the run settings"
            : RunSettingsFile is { } file && SelectingSetting().IsMatch(File.ReadAllText(file)) ? "a filter in the run settings"
            : null;
    }

    /// <summary>What VSTest must be started with.</summary>
    public StartedSettings ToStartedSettings() => StartedSettings.Describe(RunSettingsFile, item.GetMetadata("InlineRunSettings"), GetPartialReason() is not null);

    private string? RunSettingsFile => item.GetMetadata("RunSettings") is { Length: > 0 } path ? Path.GetFullPath(path, Path.GetDirectoryName(Project)!) : null;

    private bool IsTrue(string name) => item.GetMetadata(name).Equals("true", StringComparison.OrdinalIgnoreCase);

    public static ImmutableArray<PartDescription> ReadTests(ITaskItem[] items, IReadOnlyDictionary<string, string> globalProperties)
        => [.. items.Select(i => new PartDescription(i, globalProperties)).Where(static p => p.IsTest)];

    [GeneratedRegex("filter|\\bwhere\\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SelectingSetting();

    [GeneratedRegex("--[\\w-]*(filter|list-tests|explicit)[\\w-]*|@\\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SelectingArgument();
}