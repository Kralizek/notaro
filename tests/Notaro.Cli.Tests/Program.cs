using System.Text.Json;

// A validator that does what its first argument says, and records each start in the file named by MARKER.
File.AppendAllText(Environment.GetEnvironmentVariable("MARKER")!, $"{Environment.ProcessId}\n");
switch (args)
{
    case ["arguments", .. var rest]:
        Console.Out.Write(JsonSerializer.Serialize(rest));
        Console.Error.Write("child error output");
        return 0;
    case ["exit", var code]:
        return int.Parse(code, System.Globalization.CultureInfo.InvariantCulture);
    case ["touch", var path, var code]:
        try
        {
            File.AppendAllText(path, "changed");
        }
        catch (UnauthorizedAccessException)
        {
            // An unhandled exception would end the process with a signal, which is not a definitive result.
            return 1;
        }

        return int.Parse(code, System.Globalization.CultureInfo.InvariantCulture);
    case ["delete", var path]:
        Directory.Delete(path, recursive: true);
        File.WriteAllText(path, "not a folder");
        return 0;
    case ["wait"]:
        Thread.Sleep(60_000);
        return 0;
    case ["kill"]:
        System.Diagnostics.Process.GetCurrentProcess().Kill();
        Thread.Sleep(60_000);
        return 0;
    default:
        return 99;
}