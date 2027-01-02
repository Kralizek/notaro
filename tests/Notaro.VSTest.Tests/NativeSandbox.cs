using System.Diagnostics;
using System.Text.Json.Nodes;

using Notaro.Configuration;

namespace Notaro.Native.Tests;

internal sealed record TestRun(int ExitCode, string Output, int Executed);

/// <summary>A workspace with one real NUnit project in a solution, tested by the real <c>dotnet test</c> of one SDK.</summary>
internal sealed class NativeSandbox : IDisposable
{
    private readonly string _base = PhysicalPath.Resolve(Directory.CreateTempSubdirectory("notaro-native-").FullName);

    /// <param name="sdk">The major version. Both supported ones must be installed.</param>
    /// <param name="mtp">Selects Microsoft.Testing.Platform instead of VSTest.</param>
    public NativeSandbox(int sdk, bool mtp)
    {
        IsMtp = mtp;
        string packages = Path.Combine(AppContext.BaseDirectory, "packages");
        var configuration = new JsonObject { ["sdk"] = new JsonObject { ["version"] = $"{sdk}.0.100", ["rollForward"] = "latestFeature" } };
        if (mtp)
        {
            configuration["test"] = new JsonObject { ["runner"] = "Microsoft.Testing.Platform" };
        }

        Write("global.json", configuration.ToJsonString());

        // Not a repository, so the files are observed directly, except for what a build produces.
        Write("notaro.yaml", "version: 1\nroot: true\ninputs: {source: {kind: filesystem, settings: {ignore: [/T/bin/, /T/obj/]}}}\nstore: {kind: filesystem, settings: {path: ../store}}\n");
        Write("Directory.Solution.targets", $"<Project><Import Project=\"{packages}/Build/Sdk/Sdk.targets\" /></Project>");
        Write("Directory.Build.targets", $"<Project><Import Project=\"{packages}/{(mtp ? "MTP" : "VSTest")}/build/Notaro.{(mtp ? "MTP" : "VSTest")}.targets\" /></Project>");
        Write("All.slnx", "<Solution><Project Path=\"T/T.csproj\" /></Solution>");
        Write("T/T.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net{sdk}.0</TargetFramework>{(mtp ? "<OutputType>Exe</OutputType><EnableNUnitRunner>true</EnableNUnitRunner>" : "")}</PropertyGroup>
              <ItemGroup>
                {(mtp ? $"<Reference Include=\"{packages}/MTP/lib/net8.0/Notaro.MTP.dll\" />" : "<PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"18.13.0\" />")}
                <PackageReference Include="NUnit" Version="5.1.0" />
                <PackageReference Include="NUnit3TestAdapter" Version="6.4.0" />
              </ItemGroup>
            </Project>
            """);
        Write("T/Tests.cs", """
            public class Tests
            {
                [NUnit.Framework.Test]
                public void Runs()
                {
                    System.IO.File.WriteAllText(System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("MARKERS")!, System.Guid.NewGuid().ToString()), "");
                    NUnit.Framework.Assert.That(System.Environment.GetEnvironmentVariable("FAIL"), NUnit.Framework.Is.Null);
                }
            }
            """);
        Directory.CreateDirectory(Path.Combine(_base, "markers"));
    }

    public bool IsMtp { get; }

    public string Root => Path.Combine(_base, "workspace");

    public void Write(string path, string content)
    {
        string full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public async Task<TestRun> TestAsync(bool fail = false)
    {
        var start = new ProcessStartInfo("dotnet", ["test", .. IsMtp ? new[] { "--solution" } : [], "All.slnx"]) { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string inherited in start.Environment.Keys.Where(static k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase) || k.StartsWith("VSTEST", StringComparison.OrdinalIgnoreCase) || k.StartsWith("NOTARO_", StringComparison.Ordinal)).ToArray())
        {
            start.Environment.Remove(inherited);
        }

        // Set by the dotnet that runs these tests, for its own version. Nodes must not outlive the sandbox.
        start.Environment.Remove("DOTNET_HOST_PATH");
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["MARKERS"] = Path.Combine(_base, "markers");
        if (fail)
        {
            start.Environment["FAIL"] = "1";
        }

        int before = CountMarkers();
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync() + await error;
        await process.WaitForExitAsync();
        return new TestRun(process.ExitCode, output, CountMarkers() - before);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Windows keeps files of ending processes locked.
        }
    }

    private int CountMarkers() => Directory.GetFiles(Path.Combine(_base, "markers")).Length;
}

/// <summary>The same behavior is required of both test platforms.</summary>
internal static class NativeContract
{
    public static async Task AssertEvidenceReplacesOnlyUnchangedSuccesses(NativeSandbox sandbox)
    {
        TestRun cold = await sandbox.TestAsync();
        Assert.That((cold.ExitCode, cold.Executed), Is.EqualTo((0, 1)), cold.Output);
        TestRun warm = await sandbox.TestAsync();
        Assert.That((warm.ExitCode, warm.Executed), Is.EqualTo((0, 0)), warm.Output);
        Assert.That(warm.Output, Does.Contain("Notaro: reused evidence for T ["));

        sandbox.Write("T/New.cs", "public class New;");
        TestRun failed = await sandbox.TestAsync(fail: true);
        Assert.That((failed.ExitCode != 0, failed.Executed), Is.EqualTo((true, 1)), failed.Output);
        TestRun changed = await sandbox.TestAsync();
        Assert.That((changed.ExitCode, changed.Executed), Is.EqualTo((0, 1)), changed.Output);
    }
}