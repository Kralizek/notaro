using System.Runtime.InteropServices;

namespace Notaro.Cli;

/// <summary>Turns termination signals into cancellation, so that Notaro can end its child and still report.</summary>
internal sealed class SignalMonitor : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new(), _abort = new();
    private readonly List<PosixSignalRegistration> _registrations = [];

    public SignalMonitor()
    {
        foreach (PosixSignal signal in (PosixSignal[])[PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT])
        {
            _registrations.Add(PosixSignalRegistration.Create(signal, OnSignal));
        }
    }

    public CancellationToken Token => _cancellation.Token;

    /// <summary>Cancelled by a second signal: do not wait any longer.</summary>
    public CancellationToken Abort => _abort.Token;

    public PosixSignal? Received { get; private set; }

    public void Dispose()
    {
        foreach (PosixSignalRegistration registration in _registrations)
        {
            registration.Dispose();
        }
    }

    private void OnSignal(PosixSignalContext context)
    {
        context.Cancel = true;
        if (Received is null)
        {
            Received = context.Signal;
            // Not on the signal thread: continuations may take long.
            _ = _cancellation.CancelAsync();
        }
        else
        {
            _ = _abort.CancelAsync();
        }
    }
}