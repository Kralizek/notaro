using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

using Notaro.Json;

namespace Notaro.Engine.Tests;

public class RecordTests
{
    private const string Fingerprint = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Test]
    public void Attestations_round_trip_with_their_provenance()
    {
        const string json = $$$"""
            {"attester":"developer-a","data":{"failed":0,"passed":13},"executedAt":"2026-12-30T14:00:00.1234567Z","fingerprint":"{{{Fingerprint}}}","kind":"attestation","providers":{"source":{"identity":"git","version":"1.0.0"}},"validation":"vstest:example","version":1}
            """;

        ValidationRecord record = RecordJson.Read(CanonicalJson.Parse(json));

        Assert.That(record is Attestation { Attester: "developer-a" }, Is.True);
        Assert.That(Text(record), Is.EqualTo(json));
    }

    [TestCaseSource(nameof(Structures))]
    public void Structure_digests_match_the_golden_vectors(string parts, string digest)
    {
        ValidationRecord record = RecordJson.Read(CanonicalJson.Parse(Composite(parts)));

        Assert.That(record is CompositeValidation c ? c.StructureDigest : null, Is.EqualTo(digest));
    }

    [Test]
    public void Structure_does_not_depend_on_the_order_of_parts()
    {
        ValidationPart a = new(new ValidationIdentity("a"), null, PortablePath.Root, true), b = a with { Validation = new ValidationIdentity("b") };

        Assert.That(Create(a, b).StructureDigest, Is.EqualTo(Create(b, a).StructureDigest));
        Assert.That(Create(a, b with { AttestationEnabled = false }).StructureDigest, Is.Not.EqualTo(Create(a, b).StructureDigest));

        static CompositeValidation Create(params ValidationPart[] parts)
            => new() { Validation = new ValidationIdentity("root"), Fingerprint = new ValidationFingerprint(Fingerprint), Parts = [.. parts] };
    }

    [TestCase("[]")]
    [TestCase("""[{"validation":"a","workingDirectory":"."}]""")]
    [TestCase("""[{"validation":"a","workingDirectory":".","attestationEnabled":null}]""")]
    [TestCase("""[{"validation":"","workingDirectory":".","attestationEnabled":true}]""")]
    [TestCase("""[{"validation":"a","workingDirectory":"../x","attestationEnabled":true}]""")]
    [TestCase("""[{"validation":"a","workingDirectory":"/x","attestationEnabled":true}]""")]
    [TestCase("""[{"validation":"a","target":"C:/x","workingDirectory":".","attestationEnabled":true}]""")]
    [TestCase("""[{"validation":"a","workingDirectory":".","attestationEnabled":true},{"validation":"a","workingDirectory":"x","attestationEnabled":true}]""")]
    public void Malformed_structures_are_rejected(string parts)
        => Assert.That(() => RecordJson.Read(CanonicalJson.Parse(Composite(parts))), Throws.TypeOf<NotaroException>());

    [TestCase("""{"kind":"other","version":1,"validation":"a","fingerprint":"F"}""")]
    [TestCase("""{"kind":"attestation","version":2,"validation":"a","fingerprint":"F","attester":"x","executedAt":"2026-12-30T14:00:00Z","providers":{}}""")]
    [TestCase("""{"kind":"attestation","version":1,"validation":"a","fingerprint":"F","attester":"x","executedAt":"2026-12-30T14:00:00+01:00","providers":{}}""")]
    [TestCase("""{"kind":"attestation","version":1,"validation":"a","fingerprint":"F","attester":"x","executedAt":"2026-12-30T14:00:00Z"}""")]
    [TestCase("""{"kind":"attestation","version":1,"validation":"a","fingerprint":"ABC","attester":"x","executedAt":"2026-12-30T14:00:00Z","providers":{}}""")]
    public void Unknown_or_incomplete_records_are_rejected(string json)
        => Assert.That(() => RecordJson.Read(CanonicalJson.Parse(json.Replace("\"F\"", $"\"{Fingerprint}\"", StringComparison.Ordinal))), Throws.TypeOf<NotaroException>());

    [Test]
    public void Additive_properties_are_ignored()
        => Assert.That(() => RecordJson.Read(CanonicalJson.Parse(Composite("""[{"validation":"a","workingDirectory":".","attestationEnabled":true,"new":1}]"""))), Throws.Nothing);

    [TestCase("a/b", true)]
    [TestCase(".", true)]
    [TestCase("a/./b", false)]
    [TestCase("a//b", false)]
    [TestCase("a/..", false)]
    [TestCase("a\\b", false)]
    [TestCase("", false)]
    [TestCase("a/", false)]
    public void Portable_paths_are_normalized_and_contained(string path, bool valid)
        => Assert.That(() => new PortablePath(path), valid ? Throws.Nothing : Throws.TypeOf<NotaroException>());

    private static string Composite(string parts) => $$"""{"kind":"composite","version":1,"validation":"root","fingerprint":"{{Fingerprint}}","parts":{{parts}}}""";

    private static string Text(ValidationRecord record) => Encoding.UTF8.GetString(CanonicalJson.Serialize(RecordJson.Write(record)));

    private static IEnumerable<TestCaseData> Structures() => Vectors.Read("fingerprints.json", "structures")
        .Select(v => new TestCaseData(v.GetProperty("parts").GetRawText(), v.Text("digest")).SetArgDisplayNames(v.Text("name")));

    [Test]
    public void A_null_target_is_not_an_absent_one()
        => Assert.That(() => RecordJson.Read(CanonicalJson.Parse(Composite("""[{"validation":"a","workingDirectory":".","attestationEnabled":true,"target":null}]"""))), Throws.TypeOf<NotaroException>());
}