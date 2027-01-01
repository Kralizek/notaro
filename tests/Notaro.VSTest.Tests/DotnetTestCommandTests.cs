using Notaro.Build;
using Notaro.Configuration;

namespace Notaro.VSTest.Tests;

public sealed class DotnetTestCommandTests
{
    private string _root = "";

    [SetUp]
    public void Create()
    {
        _root = PhysicalPath.Resolve(Directory.CreateTempSubdirectory("notaro-command-").FullName);
        Directory.CreateDirectory(Path.Combine(_root, "A"));
        File.WriteAllText(Path.Combine(_root, "A", "A.csproj"), "");
        File.WriteAllText(Path.Combine(_root, "All.slnx"), "");
        File.WriteAllText(Path.Combine(_root, "A", "Some.slnf"), """{ "solution": { "path": "..\\All.slnx", "projects": [] } }""");
    }

    [TearDown]
    public void Delete() => Directory.Delete(_root, recursive: true);

    private static DotnetTestCommand Parse(string line) => DotnetTestCommand.Parse(["dotnet", "test", .. line.Split(' ', StringSplitOptions.RemoveEmptyEntries)])!;

    [TestCase("", "All.slnx", true)]
    [TestCase("", "A/A.csproj", false)]
    [TestCase("A", "A/A.csproj", true)]
    [TestCase("A/A.csproj -c Release --no-restore", "A/A.csproj", true)]
    [TestCase("--project A/A.csproj", "A/A.csproj", true)]
    [TestCase("--solution=All.slnx", "All.slnx", true)]
    [TestCase("--logger trx All.slnx", "All.slnx", true)]
    [TestCase("All.slnx", "A/A.csproj", false)]
    [TestCase("A/Some.slnf", "All.slnx", true)]
    [TestCase("All.slnx A", "All.slnx", false)]
    public void The_entry_is_what_the_command_names(string line, string path, bool expected) => Assert.That(Parse(line).IsEntry(Path.Combine(_root, path), _root), Is.EqualTo(expected));

    [TestCase("-c Release -p:A=B -p C=D --verbosity:quiet -m:1 -warnaserror --collect Coverage", null)]
    [TestCase("--report-trx --report-trx-filename=x.trx --crashdump --crashdump-type Mini", null)]
    [TestCase("--hangdump", "--hangdump")]
    [TestCase("--retry-failed-tests 2", "--retry-failed-tests")]
    [TestCase("--filter X", "--filter")]
    [TestCase("--minimum-expected-tests 3", "--minimum-expected-tests")]
    [TestCase("@more.rsp", "@more.rsp")]
    [TestCase("-c", "-c")]
    public void Options_are_harmless_only_when_known(string line, string? foreign) => Assert.That(Parse(line).Foreign, Is.EqualTo(foreign));

    [Test]
    public void Passed_arguments_and_no_build_are_recognized()
    {
        Assert.That((Parse("--no-build").NoBuild, Parse("-- --filter x").HasPassedArguments, Parse("--").HasPassedArguments), Is.EqualTo((true, true, false)));
        Assert.That(DotnetTestCommand.Parse(["dotnet", "run"]), Is.Null);
        Assert.That(DotnetTestCommand.OfInvocation(["bash", "test"]), Is.Null, "a script is not the command itself");
        Assert.That(DotnetTestCommand.OfInvocation(["/usr/bin/dotnet", "test"]), Is.Not.Null);
    }
}