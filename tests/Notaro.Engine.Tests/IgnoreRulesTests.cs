using Notaro.Inputs;

namespace Notaro.Engine.Tests;

public sealed class IgnoreRulesTests
{
    // Every path below what is left out is left out as well. The patterns are separated by a space.
    [TestCase("bin", "bin bin/x a/bin a/bin/x", "binary a/cabin")]
    [TestCase("bin/", "bin/x a/bin/x", "bin a/bin")]
    [TestCase("/bin", "bin bin/x", "a/bin a/bin/x")]
    [TestCase("a/bin", "a/bin a/bin/x", "bin b/a/bin")]
    [TestCase("*.log", "x.log a/x.log .log", "x.log2 x.LOG")]
    [TestCase("/*.log", "x.log", "a/x.log")]
    [TestCase("a/*/x", "a/b/x", "a/x a/b/c/x")]
    [TestCase("**/bin/", "bin/x a/b/bin/x", "bin")]
    [TestCase("a/**", "a/x a/b/c", "a")]
    [TestCase("a/**/x", "a/x a/b/x a/b/c/x", "x b/a/x a/y")]
    [TestCase("**/a/**/x", "a/x b/a/c/x", "x")]
    [TestCase("x?", "xy", "x xyz")]
    [TestCase("x[a-c!]", "xa xc x!", "xd x")]
    [TestCase("x[!a-c]", "xd x!", "xa x")]
    [TestCase("x[^a]", "xb", "xa")]
    [TestCase("x[]-]", "x] x-", "xa")]
    [TestCase("x[[:digit:]_]", "x1 x_", "xa x:")]
    [TestCase("x[\\]a]", "x] xa", "x\\")]
    [TestCase("\\!x", "!x", "x")]
    [TestCase("\\#x", "#x", "x")]
    [TestCase("#x", null, null)]
    [TestCase("\\*", "*", "x")]
    [TestCase("\u00e9*", "\u00e9 \u00e9x", "e")]
    [TestCase("*.log !important.log", "x.log a/x.log", "important.log a/important.log")]
    [TestCase("!important.log *.log", "important.log", "x")]
    [TestCase("logs/ !logs/keep", "logs/keep logs/x", "logs")]
    [TestCase("logs/* !logs/keep", "logs/x", "logs/keep")]
    [TestCase("/* !/src/", "x bin/src/y src", "src/x")]
    public void Rules_have_the_meaning_of_gitignore(string patterns, string? ignored, string? counted)
    {
        if (ignored is null)
        {
            Assert.That(() => Rules(patterns), Throws.TypeOf<NotaroException>());
            return;
        }

        IgnoreRules rules = Rules(patterns.Split(' '));
        Assert.That(ignored.Split(' ').Where(p => !IsLeftOut(rules, p)), Is.Empty, "left out");
        Assert.That(counted!.Split(' ').Where(p => IsLeftOut(rules, p)), Is.Empty, "counted");
    }

    [Test]
    public void A_space_belongs_to_a_name_only_if_it_is_not_at_the_end_or_escaped()
        => Assert.That(IsLeftOut(Rules("a b", "c\\ "), "a b") && IsLeftOut(Rules("c\\ "), "c ") && !IsLeftOut(Rules("c\\ "), "c"));

    [TestCase("")]
    [TestCase("!")]
    [TestCase("/")]
    [TestCase("!/")]
    [TestCase("# comment")]
    [TestCase("//a")]
    [TestCase("a//b")]
    [TestCase("a//")]
    [TestCase("./a")]
    [TestCase("a/../b")]
    [TestCase(" ")]
    [TestCase("a ")]
    [TestCase("a\\\\ ")]
    [TestCase("a\\  ")]
    [TestCase("a\nb")]
    [TestCase("a\r")]
    [TestCase("a\0")]
    [TestCase("a**")]
    [TestCase("**.log")]
    [TestCase("a/***/b")]
    [TestCase("bin\\Debug")]
    [TestCase("a\\")]
    [TestCase("a\\/b")]
    [TestCase("[a")]
    [TestCase("[a/b]")]
    [TestCase("[]")]
    [TestCase("[z-a]")]
    [TestCase("[\u00e9]")]
    [TestCase("[[:unknown:]]")]
    public void Patterns_that_could_silently_mean_something_else_are_rejected(string pattern)
        => Assert.That(() => Rules(pattern), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.ConfigurationInvalid).And.Message.Contains("'ignore'"));

    [Test]
    [CancelAfter(10_000)]
    public void Many_wildcards_do_not_take_exponential_time()
        => Assert.That(IsLeftOut(Rules(string.Concat(Enumerable.Repeat("*a", 50)) + "b", string.Concat(Enumerable.Repeat("**/a/", 30)) + "b"), string.Join('/', Enumerable.Repeat("a", 200)) + "/" + new string('a', 200)), Is.False);

    private static IgnoreRules Rules(params string[] patterns) => new([.. patterns], "ignore");

    private static bool IsLeftOut(IgnoreRules rules, string path)
    {
        for (int slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
        {
            if (rules.IsIgnored(path[..slash], directory: true))
            {
                return true;
            }
        }

        return rules.IsIgnored(path, directory: false);
    }
}