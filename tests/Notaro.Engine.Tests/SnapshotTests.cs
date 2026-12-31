using System.Text.Json;

using Notaro.Inputs;

namespace Notaro.Engine.Tests;

public class SnapshotTests
{
    [TestCaseSource(nameof(Snapshots))]
    public void Entries_match_the_golden_vectors(JsonElement entries, string expected)
        => Assert.That(Snapshot.Digest([.. entries.EnumerateArray().Select(Read)]), Is.EqualTo(expected));

    [TestCase("a/File", "a/file")]
    [TestCase("\u00e9", "e\u0301")]
    [TestCase("\u00c9", "e\u0301")]
    [TestCase("\u1ea5", "a\u0302\u0301")]
    [TestCase("\uac01", "\u1100\u1161\u11a8")]
    [TestCase("a\u0323\u0302", "a\u0302\u0323")]
    public void Colliding_paths_are_rejected(string first, string second)
        => Assert.That(() => Snapshot.Digest([new AbsentEntry(first), new AbsentEntry(second)]), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.InputUnsupported));

    [Test]
    public void Different_non_ascii_paths_do_not_collide()
        => Assert.That(() => Snapshot.Digest([new AbsentEntry("\u00e9"), new AbsentEntry("\u00e8"), new AbsentEntry("e"), new AbsentEntry("\U0001f600"), new AbsentEntry("\U0001f601")]), Throws.Nothing);

    private static SnapshotEntry Read(JsonElement e) => e.Text("type") switch
    {
        "file" => new FileEntry(e.Text("path"), e.GetProperty("executable").GetBoolean(), e.Text("digest")),
        "symlink" => new LinkEntry(e.Text("path"), e.Text("target")),
        _ => new AbsentEntry(e.Text("path")),
    };

    private static IEnumerable<TestCaseData> Snapshots() => Vectors.Read("fingerprints.json", "snapshots")
        .Select(static v => new TestCaseData(v.GetProperty("entries"), v.Text("entriesDigest")).SetArgDisplayNames(v.Text("name")));
}