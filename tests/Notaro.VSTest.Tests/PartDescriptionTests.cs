using Microsoft.Build.Utilities;

using Notaro.Build;
using Notaro.Configuration;

namespace Notaro.VSTest.Tests;

public sealed class PartDescriptionTests
{
    private static readonly string s_root = PhysicalPath.Resolve(Path.GetTempPath());

    private static PartDescription Describe(Dictionary<string, string>? changed = null, params (string Name, string Value)[] global)
    {
        var item = new TaskItem("x");
        foreach ((string name, string value) in new Dictionary<string, string>
        {
            ["Project"] = Path.Combine(s_root, "tests", "A", "A.csproj"),
            ["Framework"] = "net10.0",
            ["Configuration"] = "Debug",
            ["Platform"] = "AnyCPU",
            ["SdkVersion"] = "11.0.101",
            ["TestPlatform"] = "vstest",
        }.Concat(changed ?? []))
        {
            item.SetMetadata(name, value);
        }

        return new PartDescription(item, global.ToDictionary(static g => g.Name, static g => g.Value));
    }

    [Test]
    public void A_part_is_portable_and_readable()
    {
        ValidationPart part = Describe().ToPart(s_root);
        Assert.That(part.Validation.Value, Does.StartWith("vstest:tests/A/A.csproj;framework=net10.0;configuration=Debug;platform=AnyCPU;sdk=11.0.101;settings="));
        Assert.That((part.Target!.Value, part.WorkingDirectory.Value, part.AttestationEnabled), Is.EqualTo(("tests/A/A.csproj", "tests/A", true)));
        Assert.That(() => Describe().ToPart(Path.Combine(s_root, "elsewhere")), Throws.InstanceOf<NotaroException>());
    }

    [TestCase("Framework", "net11.0")]
    [TestCase("Configuration", "Release")]
    [TestCase("Platform", "x64")]
    [TestCase("RuntimeIdentifier", "linux-x64")]
    [TestCase("SdkVersion", "10.0.405")]
    [TestCase("TestPlatform", "mtp")]
    [TestCase("AllowSkippedTests", "true")]
    [TestCase("InlineRunSettings", "RunConfiguration.MaxCpuCount=1")]
    [TestCase("PlatformArguments", "--timeout 5s")]
    public void Whatever_may_change_the_result_changes_the_identity(string name, string value)
        => Assert.That(Describe(new() { [name] = value }).ToPart(s_root).Validation, Is.Not.EqualTo(Describe().ToPart(s_root).Validation));

    [Test]
    public void Only_properties_of_the_user_change_the_identity()
    {
        ValidationIdentity plain = Describe().ToPart(s_root).Validation;
        Assert.That(Describe(null, ("SolutionPath", "x"), ("VSTestNoLogo", "true"), ("NuGetInteractive", "true"), ("BuildingSolutionFile", "true")).ToPart(s_root).Validation, Is.EqualTo(plain));
        Assert.That(Describe(null, ("DefineConstants", "X")).ToPart(s_root).Validation, Is.Not.EqualTo(plain));
    }

    [TestCase("Filter", "Name~A")]
    [TestCase("ListTests", "true")]
    [TestCase("InlineRunSettings", "NUnit.Where=cat==Fast")]
    [TestCase("InlineRunSettings", "RunConfiguration.TestCaseFilter=A")]
    public void A_selection_is_partial(string name, string value) => Assert.That(Describe(new() { [name] = value }).GetPartialReason(), Is.Not.Null);

    [TestCase("--filter-method *One")]
    [TestCase("--treenode-filter /*/*")]
    [TestCase("--list-tests")]
    [TestCase("@arguments.rsp")]
    public void A_selection_by_platform_arguments_is_partial(string arguments)
        => Assert.That(Describe(new() { ["TestPlatform"] = "mtp", ["PlatformArguments"] = arguments }).GetPartialReason(), Is.Not.Null);

    [Test]
    public void Unknown_options_of_the_platform_are_partial()
    {
        Assert.That(Describe(null, ("VSTestLogger", "trx"), ("VSTestCollect", "XPlat Code Coverage"), ("VSTestFuture", "")).GetPartialReason(), Is.Null);
        Assert.That(Describe(null, ("VSTestFuture", "1")).GetPartialReason(), Is.EqualTo("VSTestFuture"));
    }
}