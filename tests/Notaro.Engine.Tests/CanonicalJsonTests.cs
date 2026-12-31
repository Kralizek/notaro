using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Engine.Tests;

public class CanonicalJsonTests
{
    [TestCaseSource(nameof(Valid))]
    public void Valid_documents_have_the_golden_form(string json, string canonical, string digest)
    {
        JsonElement element = CanonicalJson.Parse(json);

        Assert.That(Encoding.UTF8.GetString(CanonicalJson.Serialize(element)), Is.EqualTo(canonical));
        Assert.That(CanonicalJson.Digest(element), Is.EqualTo(digest));
    }

    [TestCaseSource(nameof(Invalid))]
    public void Ambiguous_documents_are_rejected(string json)
        => Assert.That(() => CanonicalJson.Parse(json), Throws.TypeOf<NotaroException>());

    [Test]
    public void Invalid_utf8_is_rejected()
        => Assert.That(() => CanonicalJson.Parse([(byte)'"', 0xC3, 0x28, (byte)'"']), Throws.TypeOf<NotaroException>());

    [Test]
    public void Constructed_strings_with_lone_surrogates_are_rejected_instead_of_replaced()
        => Assert.That(() => CanonicalJson.Serialize(new JsonObject { ["a"] = "\ud800" }), Throws.TypeOf<NotaroException>());

    private static IEnumerable<TestCaseData> Valid() => Vectors.Read("canonical-json.json", "valid")
        .Select(v => new TestCaseData(v.Text("json"), v.Text("canonical"), v.Text("sha256")).SetArgDisplayNames(v.Text("name")));

    private static IEnumerable<TestCaseData> Invalid() => Vectors.Read("canonical-json.json", "invalid")
        .Select(v => new TestCaseData(v.Text("json")).SetArgDisplayNames(v.Text("name")));
}