using Microsoft.Win32;

namespace UEManager.Core.Stores;

public sealed record SteamApp(string AppId, string InstallPath, string? BuildId);

/// <summary>Reads Steam's library list and app manifests. Never writes to Steam.</summary>
public static class SteamLibrary
{
    public static string LaunchUri(string appId) => $"steam://rungameid/{appId}";

    /// <summary>Finds an installed app in any Steam library on this machine.</summary>
    public static SteamApp? FindApp(string appId, IEnumerable<string>? steamRoots = null)
    {
        steamRoots ??= DefaultSteamRoots();
        var libraries = new List<string>();
        foreach (var root in steamRoots.Where(Directory.Exists))
        {
            libraries.Add(root);
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf))
                continue;
            try
            {
                libraries.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
            }
            catch (Exception ex) when (ex is IOException or FormatException)
            {
                Log.Warn($"Steam library list '{vdf}' could not be read: {ex.Message}");
            }
        }
        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var app = FindAppInLibrary(library, appId);
            if (app is not null)
                return app;
        }
        return null;
    }

    /// <summary>Reads the app manifest of the Steam library a game folder sits in, if it sits in one.</summary>
    public static SteamApp? FindAppInLibraryOf(string gamePath, string appId)
    {
        for (var dir = new DirectoryInfo(gamePath); dir is not null; dir = dir.Parent)
        {
            if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                return dir.Parent is null ? null : FindAppInLibrary(dir.Parent.FullName, appId);
        }
        return null;
    }

    private static SteamApp? FindAppInLibrary(string library, string appId)
    {
        var manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
        if (!File.Exists(manifest))
            return null;
        try
        {
            var parsed = ParseAppManifest(File.ReadAllText(manifest));
            if (parsed is null)
                return null;
            var install = Path.Combine(library, "steamapps", "common", parsed.Value.InstallDir);
            return Directory.Exists(install) ? new SteamApp(appId, install, parsed.Value.BuildId) : null;
        }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            Log.Warn($"Steam manifest '{manifest}' could not be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Library paths from libraryfolders.vdf. Current Steam writes "0" { "path" "D:\\SteamLibrary" ... };
    /// older versions wrote "1" "D:\\SteamLibrary" directly.
    /// </summary>
    internal static IReadOnlyList<string> ParseLibraryFolders(string vdf)
    {
        var folders = VdfNode.Parse(vdf).Child("libraryfolders");
        if (folders is null)
            return [];
        return folders.Children
            .Where(entry => entry.Key.All(char.IsAsciiDigit))
            .Select(entry => entry.Value.Value ?? entry.Value.Text("path"))
            .OfType<string>()
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static (string InstallDir, string? BuildId)? ParseAppManifest(string acf)
    {
        var state = VdfNode.Parse(acf).Child("AppState");
        var installDir = state?.Text("installdir");
        return string.IsNullOrEmpty(installDir) ? null : (installDir, state!.Text("buildid"));
    }

    private static IEnumerable<string> DefaultSteamRoots()
    {
        if (OperatingSystem.IsWindows())
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string userPath)
                yield return Path.GetFullPath(userPath);
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) is string machinePath)
                yield return machinePath;
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            yield break;
        }
        foreach (var root in LinuxSteamRoots())
            yield return root;
    }

    /// <summary>
    /// Where Steam lives on Linux: the native package (~/.steam/steam is a link to it, usually ~/.local/share/Steam),
    /// the Flatpak and the Snap. Each one that exists is returned once, links resolved.
    /// </summary>
    public static IReadOnlyList<string> LinuxSteamRoots(string? home = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "share");
        string[] candidates =
        [
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".steam", "root"),
            Path.Combine(dataHome, "Steam"),
            Path.Combine(home, ".local", "share", "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".steam", "steam"),
            Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"),
        ];
        var roots = new List<string>();
        foreach (var candidate in candidates)
        {
            if (!Directory.Exists(candidate))
                continue;
            string resolved;
            try
            {
                resolved = new DirectoryInfo(candidate).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(candidate);
            }
            catch (IOException)
            {
                resolved = Path.GetFullPath(candidate);
            }
            resolved = Path.TrimEndingDirectorySeparator(resolved);
            if (!roots.Contains(resolved, StringComparer.Ordinal))
                roots.Add(resolved);
        }
        return roots;
    }

    /// <summary>The Steam folder that lists this game folder as one of its libraries, or holds it; null when none does.</summary>
    public static string? SteamRootOf(string gamePath, IEnumerable<string>? steamRoots = null)
    {
        var full = Path.GetFullPath(gamePath);
        foreach (var root in (steamRoots ?? DefaultSteamRoots()).Where(Directory.Exists))
        {
            var libraries = new List<string> { root };
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(vdf))
                    libraries.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
            }
            catch (Exception ex) when (ex is IOException or FormatException)
            {
            }
            if (libraries.Any(library => full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(library)) + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                return root;
        }
        return null;
    }

    /// <summary>
    /// The Windows user folder Proton gives a game on Linux:
    /// &lt;library&gt;/steamapps/compatdata/&lt;app id&gt;/pfx/drive_c/users/steamuser, where the game's %LOCALAPPDATA% and
    /// %APPDATA% are. The game's own library is tried first; null when no library has a prefix for the app (the game
    /// has not run yet).
    /// </summary>
    public static string? ProtonUserFolder(string appId, string? gamePath = null, IEnumerable<string>? steamRoots = null)
    {
        var libraries = new List<string>();
        for (var dir = gamePath is null ? null : new DirectoryInfo(gamePath); dir is not null; dir = dir.Parent)
        {
            if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) && dir.Parent is not null)
            {
                libraries.Add(dir.Parent.FullName);
                break;
            }
        }
        foreach (var root in (steamRoots ?? DefaultSteamRoots()).Where(Directory.Exists))
        {
            libraries.Add(root);
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(vdf))
                    libraries.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
            }
            catch (Exception ex) when (ex is IOException or FormatException)
            {
            }
        }
        return libraries
            .Select(library => Path.Combine(library, "steamapps", "compatdata", appId, "pfx", "drive_c", "users", "steamuser"))
            .FirstOrDefault(Directory.Exists);
    }

    /// <summary>A Steam folder and the other libraries its libraryfolders.vdf lists.</summary>
    public static IReadOnlyList<string> LibrariesOf(string steamRoot)
    {
        var libraries = new List<string> { steamRoot };
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        try
        {
            if (File.Exists(vdf))
                libraries.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
        }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            Log.Warn($"Steam library list '{vdf}' could not be read: {ex.Message}");
        }
        return libraries.Where(Directory.Exists).Distinct().ToList();
    }

    /// <summary>All Steam folders this machine has, in the order they are searched.</summary>
    public static IReadOnlyList<string> SteamRoots() => DefaultSteamRoots().Where(Directory.Exists).ToList();
}
