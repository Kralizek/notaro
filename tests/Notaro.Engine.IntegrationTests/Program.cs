using Notaro.Engine.IntegrationTests;

return args is ["store-writer", var directory, var key] ? await LocalStoreTests.WriteForeverAsync(directory, new Notaro.ValidationFingerprint(key)) : 1;