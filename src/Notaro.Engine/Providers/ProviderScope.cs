using Notaro.Inputs;

namespace Notaro.Providers;

/// <summary>Owns the provider services of one invocation. Disposing it ends all of them.</summary>
internal sealed class ProviderScope(ProviderPaths paths) : IAsyncDisposable
{
    private readonly List<IAsyncDisposable> _owned = [];

    public ProviderPaths Paths => paths;

    public T Add<T>(T resource)
        where T : IAsyncDisposable
    {
        _owned.Add(resource);
        return resource;
    }

    public async ValueTask DisposeAsync() => await Task.WhenAll(_owned.Select(static o => o.DisposeAsync().AsTask())).ConfigureAwait(false);
}