using System.Collections.Immutable;
using System.Text.Json;

using Notaro.Inputs;
using Notaro.Json;

namespace Notaro.Engine.Tests;

public class EnvironmentInputTests
{
    [TestCaseSource(nameof(Environments))]
    public void Selected_variables_match_the_golden_vectors(string[] names, bool ignoreCase, Dictionary<string, string> environment, string? expected)
    {
        var input = new EnvironmentInput("build", [.. names], ignoreCase);
        if (expected is null)
        {
            Assert.That(() => input.Describe(environment, systemIgnoresCase: false), Ambiguous);
            return;
        }

        Assert.That(CanonicalJson.Digest(input.Describe(environment, systemIgnoresCase: false)), Is.EqualTo(expected));
    }

    /// <summary>There, a program that asks for one spelling gets the value of the other. Only then may the exact name find it.</summary>
    [Test]
    public void An_exact_name_is_found_as_the_system_finds_it()
    {
        var input = new EnvironmentInput("build", ["Configuration"], ignoreCase: false);
        Dictionary<string, string> exact = new() { ["Configuration"] = "Release" }, other = new() { ["CONFIGURATION"] = "Release" };

        string expected = Text(input, exact, true);
        Assert.That((string[])[Text(input, exact, false), Text(input, other, true)], Is.All.EqualTo(expected));
        Assert.That(Text(input, other, false), Is.EqualTo(Text(input, [], false)).And.Not.EqualTo(expected));
        other["Configuration"] = "Debug";
        Assert.That(() => input.Describe(other, systemIgnoresCase: true), Ambiguous);
        Assert.That(Text(input, other, false), Does.Contain("Debug").And.Not.Contain("Release"));
    }

    /// <summary>The runtime replaces bytes that it cannot decode, so two such values would look the same.</summary>
    [TestCase("secret\ufffd")]
    [TestCase("secret\ud800")]
    public void Values_that_cannot_be_told_apart_are_rejected_without_revealing_them(string value)
        => Assert.That(() => new EnvironmentInput("build", ["X"], false).Describe([KeyValuePair.Create("X", value)], false),
            Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.InputFailed).And.Message.Contains("'X'").And.Message.Not.Contains("secret"));

    [Test]
    public async Task It_reads_the_environment_of_this_process()
    {
        string name = "Environment_Input_" + Guid.NewGuid().ToString("N");
        var input = new EnvironmentInput("build", [name], ignoreCase: false);
        string unset = await Read();
        Environment.SetEnvironmentVariable(name, "value");
        try
        {
            string set = await Read();
            Assert.That((unset, set), Is.EqualTo((Expected("null"), Expected("\"value\""))));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        async Task<string> Read() => (await input.GetContributionAsync(new Validation(new ValidationIdentity("v")), new ValidationContext(PortablePath.Root), default)).Value.GetRawText();
        string Expected(string value) => $$$"""{"schema":"environment/1","ignoreCase":false,"variables":{"{{{name}}}":{{{value}}}}}""";
    }

    private static NUnit.Framework.Constraints.IResolveConstraint Ambiguous
        => Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.InputFailed).And.Message.Contains("several spellings").And.Message.Not.Contains("Release");

    private static string Text(EnvironmentInput input, Dictionary<string, string> environment, bool systemIgnoresCase) => input.Describe(environment, systemIgnoresCase).GetRawText();

    private static IEnumerable<TestCaseData> Environments() => Vectors.Read("fingerprints.json", "environments").Select(static v => new TestCaseData(
        v.GetProperty("variables").EnumerateArray().Select(static n => n.GetString()!).ToArray(), v.GetProperty("ignoreCase").GetBoolean(),
        v.GetProperty("environment").EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value.GetString()!, StringComparer.Ordinal),
        v.GetProperty("digest").ValueKind == JsonValueKind.Null ? null : v.Text("digest")).SetArgDisplayNames(v.Text("name")));
}