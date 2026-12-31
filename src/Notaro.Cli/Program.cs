using Notaro.Cli;

using var signals = new SignalMonitor();
return await new CliApplication(Console.Out, Console.Error, signals).RunAsync(args);