using System.Collections.Immutable;

using Notaro.Configuration;
using Notaro.Inputs;

namespace Notaro.Engine.Tests;

public class ConfigurationTests
{
    private const string Minimal = "version: 1\nroot: true\ninputs:\n  source:\n    kind: git\nstore:\n  kind: git\n";
    private string _directory = null!;

    [SetUp]
    public void CreateDirectory() => _directory = PhysicalPath.Resolve(Directory.CreateTempSubdirectory("notaro-config-").FullName);

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void Without_configuration_the_presets_depend_on_git()
    {
        WorkspaceConfiguration plain = ConfigurationResolver.Resolve(Create("plain/nested"));
        Directory.CreateDirectory(Path.Combine(_directory, "repository", ".git"));
        WorkspaceConfiguration git = ConfigurationResolver.Resolve(Create("repository/nested"));

        Assert.That((plain.Root, plain.Store.Kind), Is.EqualTo((Path.Combine(_directory, "plain", "nested"), "filesystem")));
        Assert.That((git.Root, git.Store.Kind), Is.EqualTo((Path.Combine(_directory, "repository"), "git")));
        Assert.That((string[])[.. plain.Inputs.Select(static i => $"{i.Key}:{i.Value.Kind}"), .. git.Inputs.Select(static i => $"{i.Key}:{i.Value.Kind}")], Is.EqualTo(new[] { "source:filesystem", "source:git" }));
    }

    [Test]
    public void An_ancestor_configuration_wins_across_a_git_boundary()
    {
        Write(Minimal);
        Directory.CreateDirectory(Path.Combine(_directory, "repository", ".git"));

        WorkspaceConfiguration configuration = ConfigurationResolver.Resolve(Create("repository/nested"));

        Assert.That(configuration.Root, Is.EqualTo(_directory));
        Assert.That(() => InputFactory.Create(configuration, Scope()), Throws.TypeOf<NotaroException>().With.Message.Contains("not inside a Git repository"));
    }

    [Test]
    public void The_closest_configuration_must_be_valid_and_is_never_merged()
    {
        Write(Minimal);
        string nested = Create("nested");
        File.WriteAllText(Path.Combine(nested, "notaro.yaml"), Minimal.Replace("root: true", "root: false", StringComparison.Ordinal));

        Assert.That(() => ConfigurationResolver.Resolve(nested), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.ConfigurationInvalid));
    }

    [Test]
    public void An_external_configuration_needs_an_explicit_root()
    {
        string checkout = Create("checkout"), trusted = Create("trusted");
        string path = Path.Combine(trusted, "notaro.yaml");
        File.WriteAllText(path, Minimal);

        WorkspaceConfiguration configuration = ConfigurationResolver.Resolve(checkout, path, checkout);

        Assert.That((configuration.Root, configuration.ConfigurationDirectory), Is.EqualTo((checkout, trusted)));
        Assert.That(() => ConfigurationResolver.Resolve(checkout, path), Throws.TypeOf<NotaroException>().With.Message.Contains("--root"));
        Assert.That(() => ConfigurationResolver.Resolve(trusted, path, checkout), Throws.TypeOf<NotaroException>());
        Assert.That(() => ConfigurationResolver.Resolve(checkout, Path.Combine(trusted, "missing.yaml"), checkout), Throws.TypeOf<NotaroException>());
        Assert.That(() => ConfigurationResolver.Resolve(checkout, null, Path.Combine(checkout, "missing")), Throws.TypeOf<NotaroException>());
    }

    [TestCase("")]
    [TestCase("[]")]
    [TestCase("version: 2\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}")]
    [TestCase("root: true\ninputs: {a: {kind: git}}\nstore: {kind: git}")]
    [TestCase("version: 1\ninputs: {a: {kind: git}}\nstore: {kind: git}")]
    [TestCase("version: 1\nroot: true\ninputs: {}\nstore: {kind: git}")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git, settings: null}}\nstore: {kind: git}")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}\nintegration: null")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {}}\nstore: {kind: git}")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}, a: {kind: git}}\nstore: {kind: git}")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}\ntypo: 1")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}\ncompositionReuse: false")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}\naliases: {t: {command: [x], compositionReuse: true}}")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}\nintegration: maybe")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}\naliases: {t: {command: []}}")]
    [TestCase("version: 1\nroot: true\ninputs: {a: {kind: git}}\nstore: {kind: git}\naliases: {t: {command: [x], directory: ../y}}")]
    public void Invalid_configurations_are_rejected(string yaml)
    {
        Write(yaml);
        Assert.That(() => ConfigurationResolver.Resolve(_directory), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.ConfigurationInvalid));
    }

    [TestCase("{kind: unknown}")]
    [TestCase("{kind: platform, settings: {os: linux}}")]
    [TestCase("{kind: executable}")]
    [TestCase("{kind: executable, settings: {command: dotnet}}")]
    [TestCase("{kind: executable, settings: {command: [dotnet], workingDirectory: elsewhere}}")]
    [TestCase("{kind: filesystem, settings: {exclude: [bin]}}")]
    [TestCase("{kind: filesystem, settings: {exclude: [], ignore: []}}")]
    [TestCase("{kind: filesystem, settings: {ignore: bin}}")]
    [TestCase("{kind: filesystem, settings: {ignore: null}}")]
    [TestCase("{kind: filesystem, settings: {ignore: [1]}}")]
    [TestCase("{kind: filesystem, settings: {ignore: [!bin]}}")]
    [TestCase("{kind: filesystem, settings: {ignore: ['']}}")]
    [TestCase("{kind: filesystem, settings: {includeGitMetadata: 1}}")]
    [TestCase("{kind: filesystem, settings: {includeGitMetadata: null}}")]
    [TestCase("{kind: filesystem, settings: {includeNotaroMetadata: true}}")]
    [TestCase("{kind: environment}")]
    [TestCase("{kind: environment, settings: {variables: []}}")]
    [TestCase("{kind: environment, settings: {variables: CI}}")]
    [TestCase("{kind: environment, settings: {variables: [1]}}")]
    [TestCase("{kind: environment, settings: {variables: ['']}}")]
    [TestCase("{kind: environment, settings: {variables: [' CI']}}")]
    [TestCase("{kind: environment, settings: {variables: ['A=B']}}")]
    [TestCase("{kind: environment, settings: {variables: [\"A\\0\"]}}")]
    [TestCase("{kind: environment, settings: {variables: [CI, CI]}}")]
    [TestCase("{kind: environment, settings: {variables: [notaro_force]}}")]
    [TestCase("{kind: environment, settings: {variables: [CI, ci], ignoreCase: true}}")]
    [TestCase("{kind: environment, settings: {variables: [\u00e9], ignoreCase: true}}")]
    [TestCase("{kind: environment, settings: {variables: [CI], ignoreCase: maybe}}")]
    [TestCase("{kind: environment, settings: {variables: [CI], values: {CI: x}}}")]
    public void Invalid_input_settings_are_rejected(string input)
    {
        Write($"version: 1\nroot: true\ninputs: {{a: {input}}}\nstore: {{kind: filesystem}}");
        Assert.That(() => InputFactory.Create(ConfigurationResolver.Resolve(_directory), Scope()), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.ConfigurationInvalid));
    }

    [Test]
    public void The_former_exclusions_explain_their_replacement()
    {
        Write("version: 1\nroot: true\ninputs: {a: {kind: filesystem, settings: {exclude: [.git]}}}\nstore: {kind: filesystem}");
        Assert.That(() => InputFactory.Create(ConfigurationResolver.Resolve(_directory), Scope()), Throws.TypeOf<NotaroException>().With.Message.Contains("'inputs.a.settings.ignore'"));
    }

    [TestCase("")]
    [TestCase("includeGitMetadata: false, ignore: []")]
    [TestCase("includeGitMetadata: true, ignore: ['**/bin/', '*.log', '!important.log', '/TestResults/']")]
    public void Settings_of_the_filesystem_are_optional(string settings)
    {
        Write($"version: 1\nroot: true\ninputs: {{a: {{kind: filesystem, settings: {{{settings}}}}}}}\nstore: {{kind: filesystem}}");
        Assert.That(() => InputFactory.Create(ConfigurationResolver.Resolve(_directory), Scope()), Throws.Nothing);
    }

    [TestCase("[CI, ci]")]
    [TestCase("[\u00e9]")]
    [TestCase("['ProgramFiles(x86)', _a-b.c]")]
    [TestCase("[CI], ignoreCase: false")]
    [TestCase("[CI, É], ignoreCase: false")]
    [TestCase("[CI, Configuration], ignoreCase: true")]
    public void Variables_are_selected_by_name(string variables)
    {
        Write($"version: 1\nroot: true\ninputs: {{a: {{kind: environment, settings: {{variables: {variables}}}}}}}\nstore: {{kind: filesystem}}");
        Assert.That(() => InputFactory.Create(ConfigurationResolver.Resolve(_directory), Scope()), Throws.Nothing);
    }

    [TestCaseSource(nameof(Aliases))]
    public void Alias_identities_match_the_golden_vectors(string name, string[] command, string directory, string[][] prefixes, string expected)
        => Assert.That(CommandResolver.IdentityOf(new AliasDeclaration(name, [.. command], new PortablePath(directory), [.. prefixes.Select(p => p.ToImmutableArray())], null)).Value, Is.EqualTo(expected));

    [Test]
    public void Commands_match_aliases_exactly_or_with_one_permitted_prefix()
    {
        Write(Minimal + "integration: expected\naliases:\n  tests: {command: [dotnet, test], optionalPrefixes: [[time], [nice, '-n', '5']], integration: required}\n  api: {command: [make], directory: api}\n");
        WorkspaceConfiguration configuration = ConfigurationResolver.Resolve(_directory);

        ResolvedCommand plain = Resolve(["dotnet", "test"]);
        Assert.That(plain.Identity.Value, Does.StartWith("alias:tests:sha256:"));
        Assert.That(plain.Integration, Is.EqualTo(IntegrationPolicy.Required));
        Assert.That(Resolve(["time", "dotnet", "test"]).Identity, Is.EqualTo(plain.Identity));
        Assert.That(Resolve(["nice", "-n", "5", "dotnet", "test"]).Identity, Is.EqualTo(plain.Identity));
        Assert.That(Resolve(["dotnet", "test"], integration: IntegrationPolicy.Optional).Integration, Is.EqualTo(IntegrationPolicy.Optional));

        foreach (string[] other in (string[][])[["dotnet", "test", "-v"], ["time", "time", "dotnet", "test"], ["Dotnet", "test"], ["make"]])
        {
            ResolvedCommand generic = Resolve(other);
            Assert.That(generic.Identity.Value, Does.StartWith("command:sha256:"));
            Assert.That(generic.Integration, Is.EqualTo(IntegrationPolicy.Expected));
        }

        Assert.That(() => Resolve(["make"], alias: "tests"), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.AliasMismatch));
        Assert.That(() => Resolve(["make"], alias: "missing"), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.AliasMismatch));

        ResolvedCommand Resolve(string[] arguments, string? alias = null, IntegrationPolicy? integration = null)
            => CommandResolver.Resolve(configuration, [.. arguments], PortablePath.Root, alias, integration);
    }

    [Test]
    public void Ambiguous_aliases_need_an_explicit_choice()
    {
        Write(Minimal + "aliases:\n  a: {command: [x, y]}\n  b: {command: [y], optionalPrefixes: [[x]]}\n");
        WorkspaceConfiguration configuration = ConfigurationResolver.Resolve(_directory);

        Assert.That(() => CommandResolver.Resolve(configuration, ["x", "y"], PortablePath.Root), Throws.TypeOf<NotaroException>().With.Message.Contains("--alias"));
        Assert.That(CommandResolver.Resolve(configuration, ["x", "y"], PortablePath.Root, "b").Identity.Value, Does.StartWith("alias:b:"));
    }

    private Providers.ProviderScope Scope() => new(new ProviderPaths(_directory, _directory));

    private string Create(string path) => Directory.CreateDirectory(Path.Combine(_directory, path)).FullName;

    private void Write(string yaml) => File.WriteAllText(Path.Combine(_directory, "notaro.yaml"), yaml);

    private static IEnumerable<TestCaseData> Aliases() => Vectors.Read("fingerprints.json", "aliases").Select(static v => new TestCaseData(
        v.Text("alias"), Strings(v.GetProperty("command")), v.Text("directory"), v.GetProperty("optionalPrefixes").EnumerateArray().Select(Strings).ToArray(), v.Text("identity")).SetArgDisplayNames(v.Text("name")));

    private static string[] Strings(System.Text.Json.JsonElement array) => [.. array.EnumerateArray().Select(static a => a.GetString()!)];
}