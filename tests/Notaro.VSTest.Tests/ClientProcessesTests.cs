using System.IO.Pipes;

using Notaro.Build;

namespace Notaro.VSTest.Tests;

public sealed class ClientProcessesTests
{
    /// <summary>An MSBuild server finds the command it works for through such a connection. Here both ends are this process.</summary>
    [Test]
    public async Task The_client_of_a_pipe_is_found()
    {
        // The runtime may have connections to itself already.
        int before = CountOwn();

        string name = "notaro-" + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync());

        Assert.That(CountOwn(), Is.GreaterThan(before));

        static int CountOwn() => ClientProcesses.Find().Count(static p => p == Environment.ProcessId);
    }

    [Test]
    public void The_arguments_of_a_process_are_exact()
    {
        string[] own = Environment.GetCommandLineArgs()[1..];
        Assert.That(own, Is.Not.Empty);
        Assert.That(ClientProcesses.ReadArguments(Environment.ProcessId)!.TakeLast(own.Length), Is.EqualTo(own));
    }
}