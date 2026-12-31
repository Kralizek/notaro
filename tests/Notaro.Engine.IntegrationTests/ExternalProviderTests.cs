using Notaro.Inputs;
using Notaro.Providers;

namespace Notaro.Engine.IntegrationTests;

[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ExternalProviderTests : IDisposable
{
    private static readonly Validation s_validation = new(new ValidationIdentity("vstest:example"), new PortablePath("tests/a.csproj"));
    private static readonly ValidationContext s_context = new(new PortablePath("tests"));
    private readonly string _directory = Directory.CreateTempSubdirectory("notaro-providers-").FullName;
    private readonly List<string> _diagnostics = [];

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Test]
    public async Task Plugins_receive_the_validation_and_its_physical_directory()
    {
        FingerprintContribution contribution = await Plugin("echo").GetContributionAsync(s_validation, s_context, default);

        Assert.That(contribution.Value.GetProperty("operation").GetString(), Is.EqualTo("getContribution"));
        Assert.That(contribution.Value.GetProperty("validation").GetProperty("target").GetString(), Is.EqualTo("tests/a.csproj"));
        Assert.That(contribution.Value.GetProperty("context").GetProperty("workingDirectory").GetString(), Is.EqualTo(Path.Combine(_directory, "tests")));
        Assert.That(contribution.Provenance, Is.EqualTo(new ProviderProvenance("fixture", "1.0.0")));
        Assert.That(string.Concat(_diagnostics), Does.Contain("plugin diagnostics"));

        FingerprintContribution untargeted = await Plugin("echo").GetContributionAsync(new Validation(new ValidationIdentity("x")), s_context, default);
        Assert.That(untargeted.Value.GetProperty("validation").TryGetProperty("target", out _), Is.False);
    }

    [Test]
    public async Task An_explicit_null_is_a_value()
        => Assert.That((await Plugin("null").GetContributionAsync(s_validation, s_context, default)).Value.ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.Null));

    [TestCase("missing")]
    [TestCase("no-provenance")]
    [TestCase("empty-identity")]
    [TestCase("empty-version")]
    [TestCase("version")]
    [TestCase("duplicate")]
    [TestCase("garbage")]
    [TestCase("two")]
    [TestCase("silent")]
    public void Malformed_plugin_responses_are_protocol_errors(string mode)
        => Assert.That(async () => await Plugin(mode).GetContributionAsync(s_validation, s_context, default), Fails(DiagnosticCodes.ProviderProtocol));

    [Test]
    public void A_failing_plugin_is_an_error()
        => Assert.That(async () => await Plugin("fail").GetContributionAsync(s_validation, s_context, default), Fails(DiagnosticCodes.ProviderFailed));

    [Test]
    public async Task Store_plugins_are_checked_and_may_not_support_synchronization()
    {
        var key = new ValidationFingerprint(new string('a', 64));

        Assert.That(async () => await Store("wrong-key").FindAsync([key], default), Fails(DiagnosticCodes.ProviderProtocol));
        Assert.That(async () => await Store("no-revision").FindAsync([key], default), Fails(DiagnosticCodes.ProviderProtocol));
        Assert.That(async () => await Store("unknown-result").RemoveAsync(key, new StoreRevision("r"), default), Fails(DiagnosticCodes.ProviderProtocol));
        Assert.That(async () => await Store("not-supported").RemoveAsync(key, new StoreRevision("r"), default), Fails(DiagnosticCodes.ProviderProtocol));
        Assert.That(await Store("not-supported").RefreshAsync(default), Is.EqualTo(SynchronizationResult.NotSupported));

        PluginStore Store(string mode) => new(Process(mode));
    }

    [Test]
    public async Task Concurrent_first_calls_share_one_service_that_ends_with_its_owner()
    {
        ServiceProcess service = Service("slow");
        FingerprintContribution[] results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => new ServiceInput(service).GetContributionAsync(s_validation, s_context, default)));

        Assert.That(results.Select(static r => r.Value.GetProperty("pid").GetInt32()).Distinct().Count(), Is.EqualTo(1));
        Assert.That(results[0].Value.GetProperty("hasTarget").GetBoolean(), Is.True);
        await service.DisposeAsync();

        Assert.That(Directory.GetFiles(_directory, "started-*"), Has.Length.EqualTo(1));
        Assert.That(Directory.GetFiles(_directory, "stopped-*"), Has.Length.EqualTo(1), "it must stop by itself when its input ends");
    }

    [TestCase("store", DiagnosticCodes.ProviderProtocol)]
    [TestCase("empty", DiagnosticCodes.ProviderProtocol)]
    [TestCase("no-provenance", DiagnosticCodes.ProviderProtocol)]
    [TestCase("empty-identity", DiagnosticCodes.ProviderProtocol)]
    [TestCase("empty-version", DiagnosticCodes.ProviderProtocol)]
    [TestCase("exit", DiagnosticCodes.ProviderFailed)]
    [TestCase("die", DiagnosticCodes.ProviderFailed)]
    public async Task Misbehaving_services_are_errors(string mode, string code)
    {
        await using ServiceProcess service = Service(mode);
        Assert.That(async () => await new ServiceInput(service).GetContributionAsync(s_validation, s_context, default), Fails(code));
        Assert.That(Directory.GetFiles(_directory, "started-*"), Has.Length.EqualTo(1), "a failed service is not started again");
    }

    [Test]
    public async Task Missing_store_operations_are_errors_but_missing_synchronization_is_not()
    {
        await using ServiceProcess service = Service("no-store");
        var store = new ServiceStore(service);

        Assert.That(await store.PublishAsync(default), Is.EqualTo(SynchronizationResult.NotSupported));
        Assert.That(async () => await store.FindAsync([new ValidationFingerprint(new string('a', 64))], default), Fails(DiagnosticCodes.ProviderProtocol));
    }

    [Test]
    public async Task Cancelling_one_call_leaves_the_service_usable_and_a_stubborn_service_is_terminated()
    {
        await using (ServiceProcess hanging = Service("hang"))
        {
            using var cancellation = new CancellationTokenSource(1500);
            Assert.That(async () => await new ServiceInput(hanging).GetContributionAsync(s_validation, s_context, cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
        }

        ServiceProcess stubborn = Service("stubborn");
        FingerprintContribution contribution = await new ServiceInput(stubborn).GetContributionAsync(s_validation, s_context, default);
        await stubborn.DisposeAsync();

        int pid = contribution.Value.GetProperty("pid").GetInt32();
        Assert.That(() => System.Diagnostics.Process.GetProcesses().Any(p => p.Id == pid), Is.False.After(2000, 50));
    }

    private static NUnit.Framework.Constraints.IResolveConstraint Fails(string code) => Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(code);

    private PluginInput Plugin(string mode) => new(Process(mode));

    private PluginProcess Process(string mode) => new("fixture", Fixtures.Command("plugin", mode), ProviderDirectory.Config, Paths());

    private ServiceProcess Service(string mode) => new("fixture", Fixtures.Command("service", mode, _directory), ProviderDirectory.Config, Paths());

    private ProviderPaths Paths() => new(_directory, _directory, text =>
    {
        lock (_diagnostics)
        {
            _diagnostics.Add(text);
        }
    });
}