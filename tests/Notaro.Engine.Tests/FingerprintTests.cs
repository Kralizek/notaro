using System.Text.Json;

using Notaro.Json;

namespace Notaro.Engine.Tests;

public class FingerprintTests
{
    [TestCaseSource(nameof(Fingerprints))]
    public void Fingerprints_match_the_golden_vectors(string validation, string inputs, string expected)
        => Assert.That(Compute(validation, inputs).Value, Is.EqualTo(expected));

    [TestCaseSource(nameof(Commands))]
    public void Command_identities_match_the_golden_vectors(string[] arguments, string directory, string expected)
        => Assert.That(Fingerprinting.CommandIdentity(arguments, new PortablePath(directory)).Value, Is.EqualTo(expected));

    [Test]
    public void The_documented_command_vector_is_pinned()
        => Assert.That(Fingerprinting.CommandIdentity(["dotnet", "test"], PortablePath.Root).Value,
            Is.EqualTo("command:sha256:e999a349e95516483fff7cbb4a20a4fd5df77cda936314a408f95b1db89cf618"));

    [Test]
    public void A_missing_value_is_an_error_and_not_null()
        => Assert.That(() => Fingerprinting.Compute(new ValidationIdentity("x"), [KeyValuePair.Create("source", default(JsonElement))]), Throws.TypeOf<NotaroException>());

    [Test]
    public void Inputs_must_exist_and_have_unique_names()
    {
        KeyValuePair<string, JsonElement> input = KeyValuePair.Create("a", CanonicalJson.Parse("1"));

        Assert.That(() => Fingerprinting.Compute(new ValidationIdentity("x"), []), Throws.TypeOf<NotaroException>());
        Assert.That(() => Fingerprinting.Compute(new ValidationIdentity("x"), [input, input]), Throws.TypeOf<NotaroException>());
    }

    private static ValidationFingerprint Compute(string validation, string inputs) => Fingerprinting.Compute(
        new ValidationIdentity(validation), CanonicalJson.Parse(inputs).EnumerateObject().Select(p => KeyValuePair.Create(p.Name, p.Value)));

    private static IEnumerable<TestCaseData> Fingerprints() => Vectors.Read("fingerprints.json", "fingerprints")
        .Select(v => new TestCaseData(v.Text("validation"), v.Text("inputs"), v.Text("fingerprint")).SetArgDisplayNames(v.Text("name")));

    private static IEnumerable<TestCaseData> Commands() => Vectors.Read("fingerprints.json", "commands")
        .Select(v => new TestCaseData(v.GetProperty("args").EnumerateArray().Select(a => a.GetString()!).ToArray(), v.Text("directory"), v.Text("identity")).SetArgDisplayNames(v.Text("name")));
}