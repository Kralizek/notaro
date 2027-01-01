using System.Text.Json;

using Notaro.Cli.Tests;

if (args is ["plugin-input"])
{
    // An input that depends on the validation, and that a script can break.
    if (File.Exists(Environment.GetEnvironmentVariable("MARKER") + ".broken"))
    {
        return 1;
    }

    JsonElement request = JsonElement.Parse(Console.In.ReadToEnd());
    Console.Write(JsonSerializer.Serialize(new { version = 1, value = request.GetProperty("validation").GetProperty("identity").GetString(), provenance = new { identity = "fixture", version = "1" } }));
    return 0;
}

if (args is ["slow-input", var started])
{
    File.AppendAllText(started, $"{Environment.ProcessId}\n");
    Thread.Sleep(60_000);
    return 0;
}

// A validator that does what its first argument says, and records each start in the file named by MARKER.
// Several may start at once. Only one may have the file open, or a line could replace that of another.
for (var waiting = System.Diagnostics.Stopwatch.StartNew(); ;)
{
    try
    {
        using var marker = new FileStream(Environment.GetEnvironmentVariable("MARKER")!, FileMode.Append, FileAccess.Write, FileShare.None);
        marker.Write(System.Text.Encoding.UTF8.GetBytes($"{Environment.ProcessId}\n"));
        break;
    }
    catch (IOException) when (waiting.Elapsed < TimeSpan.FromSeconds(10))
    {
        Thread.Sleep(5);
    }
}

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
    case ["native"]:
        return await NativeFixture.RunAsync(Environment.GetEnvironmentVariable("SCRIPT") ?? "");
    case ["wait"]:
        Thread.Sleep(60_000);
        return 0;
    case ["kill"]:
        if (OperatingSystem.IsWindows())
        {
            // There are no signals. An access violation is an end that says as little about the result.
            Environment.Exit(unchecked((int)0xC0000005));
        }

        System.Diagnostics.Process.GetCurrentProcess().Kill();
        Thread.Sleep(60_000);
        return 0;
    default:
        return 99;
}