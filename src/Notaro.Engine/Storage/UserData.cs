using System.Collections.Immutable;

namespace Notaro.Storage;

/// <summary>What Notaro keeps for the current user, outside of any workspace unless that contains the user's data itself.</summary>
internal static class UserData
{
    /// <summary>Of workspaces without a configured folder. Relative if the user has no folder for local application data.</summary>
    public static string Stores => PathOf("stores");

    /// <inheritdoc cref="Stores"/>
    public static string Sessions => PathOf("sessions");

    /// <summary>Everything that Notaro owns there.</summary>
    public static ImmutableArray<string> Directories => [Stores, Sessions];

    private static string PathOf(string name)
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "notaro", name);
}