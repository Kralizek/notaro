using System.Text.Json;

namespace Notaro.Engine.Tests;

internal static class Vectors
{
    public static IEnumerable<JsonElement> Read(string file, string group)
        => JsonElement.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors", file))).GetProperty(group).EnumerateArray();

    public static string Text(this JsonElement vector, string name) => vector.GetProperty(name).GetString()!;
}