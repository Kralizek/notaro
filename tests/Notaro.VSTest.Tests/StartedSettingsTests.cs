using System.Text.Json;

using Notaro.Build;

namespace Notaro.VSTest.Tests;

public sealed class StartedSettingsTests
{
    private string _file = "", _result = "";

    [SetUp]
    public void Create()
    {
        string directory = Directory.CreateTempSubdirectory("notaro-started-").FullName;
        (_file, _result) = (Path.Combine(directory, "a b.runsettings"), Path.Combine(directory, "result.json"));
        File.WriteAllText(_file, "<RunSettings />");
    }

    [TearDown]
    public void Delete() => Directory.Delete(Path.GetDirectoryName(_file)!, recursive: true);

    private StartedSettings? Start(params string[] arguments)
    {
        File.WriteAllText(_result, JsonSerializer.Serialize(new { passed = 1, started = CountingLogger.DescribeStart(["vstest.console.dll", "--logger:notaro;Result=x", "A.dll", .. arguments]) }));
        return StartedSettings.Read(_result);
    }

    [Test]
    public void The_command_line_of_VSTest_matches_the_description_of_the_same_settings()
    {
        Assert.That(Start(), Is.EqualTo(StartedSettings.Describe(null, "", false)));
        Assert.That(Start("--settings:" + _file, "--", "A.B=1", "C.D=2"), Is.EqualTo(StartedSettings.Describe(_file, "A.B=1;;C.D=2;", false)));
        Assert.That(Start("--", "A.B=1", "C.D=2"), Is.EqualTo(StartedSettings.Describe(null, "\r\n  A.B=1\r\n  C.D=2\n", false)), "lines");
    }

    [Test]
    public void Every_difference_is_seen()
    {
        StartedSettings described = StartedSettings.Describe(_file, "A.B=1", false);
        string settings = "--settings:" + _file;
        Assert.That(Start(settings, "--", "A.B=1"), Is.EqualTo(described));
        Assert.That(Start("--", "A.B=1"), Is.Not.EqualTo(described), "no file");
        Assert.That(Start(settings, "--", "A.B=2"), Is.Not.EqualTo(described), "another inline setting");
        Assert.That(Start("--", "A=1B=2"), Is.Not.EqualTo(StartedSettings.Describe(null, "A=1;B=2", false)), "one setting instead of two");
        Assert.That(Start(settings, "--testCaseFilter:X", "--", "A.B=1"), Is.Not.EqualTo(described), "a filter");
        Assert.That(Start(settings, "--listTests", "--", "A.B=1"), Is.Not.EqualTo(described), "a list");
        File.WriteAllText(_file, "<RunSettings></RunSettings>");
        Assert.That(Start(settings, "--", "A.B=1"), Is.Not.EqualTo(described), "another content");
        Assert.That(Start("--settings:" + _file + ".missing"), Is.Null, "a file that cannot be read");
        File.WriteAllText(_result, "{}");
        Assert.That(StartedSettings.Read(_result), Is.Null, "no description");
    }

    [TestCase("""-a  "b c"	d""", "-a|b c|d")]
    [TestCase("""a\b "C:\x y\\" \"q\" "say ""hi"" x" """, """a\b|C:\x y\|"q"|say "hi" x""")]
    [TestCase("""exec "" p"q r"s""", "exec||pq rs")]
    [TestCase("", "")]
    public void A_command_is_split_like_a_process_start_does_it(string line, string expected)
    {
        Assert.That(string.Join('|', ModuleCommand.Split(line)), Is.EqualTo(expected));
        Assert.That(ModuleCommand.Digest(ModuleCommand.Split("a b")), Is.EqualTo(ModuleCommand.Digest(["a", "b"])).And.Not.EqualTo(ModuleCommand.Digest(["a b"])));
    }
}