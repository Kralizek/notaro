using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.Extensions.TestFramework;

namespace Notaro.MTP.Launcher;

/// <summary>Answers the SDK with an empty session. It reports no tests, because none were executed.</summary>
internal sealed class ReusedModule : ITestFramework
{
    public string Uid => "Notaro.Reused";

    public string Version => "1";

    public string DisplayName => "Notaro";

    public string Description => "Runs nothing, because evidence covers this module.";

    /// <param name="pipe">Null when the SDK did not ask for its own protocol.</param>
    public static async Task<int> RunAsync(string? pipe)
    {
        // A session without tests ends with 8. Ignoring it here affects only this process, in which the user's own policy for
        // test modules has nothing to decide. The variable would take precedence over the argument.
        Environment.SetEnvironmentVariable("TESTINGPLATFORM_EXITCODE_IGNORE", null);
        ITestApplicationBuilder builder = await TestApplication.CreateBuilderAsync([.. pipe is null ? [] : new[] { "--server", "dotnettestcli", "--dotnet-test-pipe", pipe }, "--ignore-exit-code", "8"]);
        builder.RegisterTestFramework(static _ => new TestFrameworkCapabilities(), static (_, _) => new ReusedModule());
        using ITestApplication application = await builder.BuildAsync();
        return await application.RunAsync();
    }

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context) => Task.FromResult(new CreateTestSessionResult { IsSuccess = true });

    public Task ExecuteRequestAsync(ExecuteRequestContext context)
    {
        context.Complete();
        return Task.CompletedTask;
    }

    public Task<CloseTestSessionResult> CloseTestSessionAsync(CloseTestSessionContext context) => Task.FromResult(new CloseTestSessionResult { IsSuccess = true });
}