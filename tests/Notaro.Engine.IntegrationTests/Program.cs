using Notaro.Engine.IntegrationTests;

// The test assembly doubles as the helper processes that the tests start.
return args switch
{
    ["store-writer", var directory, var key] => await LocalStoreTests.WriteForeverAsync(directory, new Notaro.ValidationFingerprint(key)),
    ["plugin", var mode, .. var rest] => await PluginFixture.RunAsync(mode, rest),
    ["service", var mode, .. var rest] => await ServiceFixture.RunAsync(mode, rest),
    _ => 1,
};