using Notaro.Engine.IntegrationTests;

// The test assembly doubles as the helper processes that the tests start.
return args switch
{
    ["store-writer", var directory, var key] => await LocalStoreTests.WriteForeverAsync(directory, new Notaro.ValidationFingerprint(key)),
    ["plugin", var mode, .. var rest] => await PluginFixture.RunAsync(mode, rest),
    ["service", var mode, .. var rest] => await ServiceFixture.RunAsync(mode, rest),
    ["git-sync", var repository, var operation, var checkpoint] => await GitStoreTests.DieAtAsync(repository, operation, checkpoint),
    _ => 1,
};