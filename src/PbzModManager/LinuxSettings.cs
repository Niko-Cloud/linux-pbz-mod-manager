using System.Text.Json;
using UEManager.Core;
using UEManager.Core.Storage;

namespace PbzModManager;

/// <summary>
/// How this app starts a copy of the game that Steam does not know: its exe, the Proton build, start arguments, and
/// whether Wine loads UE4SS. Kept in linux.json in the data folder.
/// </summary>
public sealed class LinuxSettings
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>The exe to start; null for the game's own (platform/steam/PBZ.exe).</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>The folder of the chosen Proton build; null for the first one found.</summary>
    public string? ProtonFolder { get; set; }

    public string? Arguments { get; set; }

    /// <summary>The Wine prefix folder (the one holding pfx); null for this app's own.</summary>
    public string? PrefixFolder { get; set; }

    /// <summary>Starts the game through its Steam shortcut (as Play in Steam does) instead of with Proton from this app.</summary>
    public bool LaunchThroughShortcut { get; set; } = true;

    /// <summary>Starts with WINEDLLOVERRIDES for UE4SS's proxy DLL.</summary>
    public bool LoadUe4ss { get; set; } = true;

    /// <summary>Starts through umu-run when it is installed.</summary>
    public bool UseUmu { get; set; } = true;

    /// <summary>The Mods page's boxes the player folded up, by mod number (or mod id).</summary>
    public List<string> CollapsedModPages { get; set; } = [];

    private static string FileOf(AppPaths paths) => Path.Combine(paths.Root, "linux.json");

    public static LinuxSettings Load(AppPaths paths)
    {
        try
        {
            if (File.Exists(FileOf(paths)))
                return JsonSerializer.Deserialize<LinuxSettings>(File.ReadAllText(FileOf(paths))) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn($"'{FileOf(paths)}' could not be read: {ex.Message}");
        }
        return new();
    }

    public void Save(AppPaths paths)
    {
        try
        {
            File.WriteAllText(FileOf(paths), JsonSerializer.Serialize(this, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"'{FileOf(paths)}' could not be saved: {ex.Message}");
        }
    }
}
