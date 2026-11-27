using System.Text;

namespace UEManager.Core.Stores;

/// <summary>A Proton build on this machine: Valve's in a Steam library, or a custom one such as GE-Proton.</summary>
/// <param name="Folder">The folder that holds the <c>proton</c> script.</param>
/// <param name="Custom">From compatibilitytools.d (GE-Proton and the like) rather than a Steam library.</param>
/// <param name="InternalName">Steam's name for the tool, as its compatibility setting stores it: proton_experimental,
/// proton_10, proton_316, or a custom tool's compat_tools key such as GE-Proton9-27.</param>
public sealed record ProtonTool(string Name, string Folder, bool Custom, string? InternalName = null)
{
    public string Script => Path.Combine(Folder, "proton");
}

/// <summary>
/// Launch options in Steam's form: <c>NAME=value … wrapper … %command% game arguments</c>, such as
/// <c>PROTON_ENABLE_WAYLAND=1 mangohud %command% -dx12</c>.
/// </summary>
/// <param name="Environment">NAME=value words before the command.</param>
/// <param name="Wrappers">Programs that start the game, such as mangohud or gamemoderun, with their own arguments.</param>
/// <param name="GameArguments">What the game gets: the words after %command%, or all of them without it.</param>
public sealed record LaunchOptionParts(IReadOnlyDictionary<string, string> Environment, IReadOnlyList<string> Wrappers,
    IReadOnlyList<string> GameArguments);

/// <summary>How to start a Windows exe with Proton: the program, its arguments, the environment and the folder.</summary>
public sealed record ProtonLaunch(string FileName, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment,
    string WorkingDirectory);

/// <summary>
/// Finds the Proton builds on this machine and starts a game with one of them, outside Steam: for a copy of a game that
/// Steam does not know, as Heroic and Lutris do. With umu-run installed it goes through umu, which runs Proton in the
/// Steam Runtime as Steam would; without it the proton script is run directly.
/// </summary>
public static class ProtonTools
{
    /// <summary>Every Proton build: custom ones first (newest first), then Valve's (Experimental, then newest first).</summary>
    public static IReadOnlyList<ProtonTool> Find(IEnumerable<string>? steamRoots = null, IEnumerable<string>? extraToolFolders = null)
    {
        var roots = (steamRoots ?? SteamLibrary.SteamRoots()).ToList();
        var custom = roots.Select(root => Path.Combine(root, "compatibilitytools.d"))
            .Concat(extraToolFolders ?? ["/usr/share/steam/compatibilitytools.d"]);
        var tools = new List<ProtonTool>();
        foreach (var folder in custom)
            tools.AddRange(ToolsIn(folder, isCustom: true));
        foreach (var library in roots.SelectMany(SteamLibrary.LibrariesOf).Distinct())
            tools.AddRange(ToolsIn(Path.Combine(library, "steamapps", "common"), isCustom: false));

        return tools
            .GroupBy(t => Path.GetFullPath(t.Folder)).Select(g => g.First())
            .OrderBy(t => t.Custom ? 0 : 1)
            .ThenBy(t => t.Name.Contains("Experimental", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(t => t.Name, NaturalOrder.Instance)
            .ToList();
    }

    private static IEnumerable<ProtonTool> ToolsIn(string folder, bool isCustom)
    {
        string[] candidates;
        try
        {
            candidates = Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var candidate in candidates)
        {
            if (File.Exists(Path.Combine(candidate, "proton")))
                yield return new ProtonTool(DisplayName(candidate), candidate, isCustom,
                    isCustom ? CompatToolKey(candidate) ?? Path.GetFileName(candidate) : ValveInternalName(Path.GetFileName(candidate)));
        }
    }

    /// <summary>The display_name of compatibilitytool.vdf, else the folder's name.</summary>
    private static string DisplayName(string folder)
    {
        var vdf = Path.Combine(folder, "compatibilitytool.vdf");
        try
        {
            if (File.Exists(vdf) && VdfNode.Parse(File.ReadAllText(vdf)).Child("compatibilitytools")?.Child("compat_tools") is { } tools
                && tools.Children.FirstOrDefault().Value?.Text("display_name") is { Length: > 0 } name)
                return name;
        }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
        }
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
    }

    /// <summary>The key of a custom tool's compatibilitytool.vdf (its name in Steam's settings), or null.</summary>
    private static string? CompatToolKey(string folder)
    {
        var vdf = Path.Combine(folder, "compatibilitytool.vdf");
        try
        {
            return File.Exists(vdf)
                ? VdfNode.Parse(File.ReadAllText(vdf)).Child("compatibilitytools")?.Child("compat_tools")?.Children.FirstOrDefault().Key
                : null;
        }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Steam's name for one of Valve's Proton folders: "Proton - Experimental" is proton_experimental, "Proton Hotfix"
    /// proton_hotfix, "Proton 10.0" proton_10, "Proton 3.16" proton_316.
    /// </summary>
    internal static string? ValveInternalName(string folderName)
    {
        if (folderName.Equals("Proton - Experimental", StringComparison.OrdinalIgnoreCase))
            return "proton_experimental";
        if (folderName.Equals("Proton Hotfix", StringComparison.OrdinalIgnoreCase))
            return "proton_hotfix";
        var match = System.Text.RegularExpressions.Regex.Match(folderName, @"^Proton (\d+)\.(\d+)$");
        if (!match.Success)
            return null;
        return match.Groups[2].Value == "0"
            ? $"proton_{match.Groups[1].Value}"
            : $"proton_{match.Groups[1].Value}{match.Groups[2].Value}";
    }

    /// <summary>
    /// The Proton Steam uses for an app or shortcut (its Compatibility setting, CompatToolMapping in config.vdf), else
    /// Steam's default for all games (the mapping for app 0). Null when Steam has neither.
    /// </summary>
    /// <returns>Steam's name for the tool, and whether it is the default rather than the app's own choice.</returns>
    public static (string Name, bool IsDefault)? SteamChoice(string appId, IEnumerable<string>? steamRoots = null)
    {
        foreach (var root in steamRoots ?? SteamLibrary.SteamRoots())
        {
            var config = Path.Combine(root, "config", "config.vdf");
            try
            {
                if (!File.Exists(config))
                    continue;
                var mapping = VdfNode.Parse(File.ReadAllText(config)).Child("InstallConfigStore")?.Child("Software")?.Child("Valve")
                    ?.Child("Steam")?.Child("CompatToolMapping");
                if (mapping?.Child(appId)?.Text("name") is { Length: > 0 } own)
                    return (own, false);
                if (mapping?.Child("0")?.Text("name") is { Length: > 0 } fallback)
                    return (fallback, true);
            }
            catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
            {
                Log.Warn($"Steam's settings '{config}' could not be read: {ex.Message}");
            }
        }
        return null;
    }

    /// <summary>The installed tool Steam calls this name, or null.</summary>
    public static ProtonTool? ByInternalName(IEnumerable<ProtonTool> tools, string internalName) =>
        tools.FirstOrDefault(t => string.Equals(t.InternalName, internalName, StringComparison.OrdinalIgnoreCase));

    /// <summary>umu-run on the PATH, or null.</summary>
    public static string? FindUmuRun() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, "umu-run"))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// The command that starts <paramref name="exe"/> with <paramref name="tool"/>.
    /// </summary>
    /// <param name="prefixRoot">The game's own prefix folder; Proton keeps the Wine prefix in its pfx folder, umu uses that same pfx.</param>
    /// <param name="arguments">Start arguments as typed, with "quotes" for one holding spaces.</param>
    /// <param name="dllOverrides">WINEDLLOVERRIDES, such as "dwmapi=n,b" for UE4SS; null for none.</param>
    /// <param name="umuRun">umu-run to start through; null runs the proton script directly.</param>
    /// <param name="steamRoot">Steam's folder, which the proton script asks for; without Steam the prefix folder stands in.</param>
    public static ProtonLaunch Command(ProtonTool tool, string exe, string prefixRoot, string? arguments, string? dllOverrides,
        string? umuRun, string? steamRoot)
    {
        var options = ParseLaunchOptions(arguments);
        // The player's variables first; the ones that make the start work are this app's.
        var environment = new Dictionary<string, string>(options.Environment);
        if (!string.IsNullOrWhiteSpace(dllOverrides))
            environment["WINEDLLOVERRIDES"] = MergeOverrides(dllOverrides, options.Environment.GetValueOrDefault("WINEDLLOVERRIDES"));
        var folder = Path.GetDirectoryName(exe) ?? prefixRoot;
        string launcher;
        List<string> launcherArguments;
        if (umuRun is not null)
        {
            // umu takes the prefix folder as Steam lays it out (compatdata/<id>, holding pfx), like
            // STEAM_COMPAT_DATA_PATH: given pfx itself, it would nest Proton's files in there.
            environment["PROTONPATH"] = tool.Folder;
            environment["WINEPREFIX"] = prefixRoot;
            environment["GAMEID"] = "0";
            (launcher, launcherArguments) = (umuRun, [exe, .. options.GameArguments]);
        }
        else
        {
            environment["STEAM_COMPAT_DATA_PATH"] = prefixRoot;
            environment["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = steamRoot ?? prefixRoot;
            (launcher, launcherArguments) = (tool.Script, ["run", exe, .. options.GameArguments]);
        }
        // Wrappers start the launcher, as Steam puts them before %command%: mangohud umu-run PBZ.exe.
        return options.Wrappers.Count == 0
            ? new ProtonLaunch(launcher, launcherArguments, environment, folder)
            : new ProtonLaunch(options.Wrappers[0], [.. options.Wrappers.Skip(1), launcher, .. launcherArguments], environment, folder);
    }

    public const string CommandToken = "%command%";

    /// <summary>
    /// Splits launch options as Steam reads them: NAME=value words at the start are variables; with %command%, the
    /// other words before it are wrappers and the words after it the game's arguments; without it, all the rest is the
    /// game's arguments.
    /// </summary>
    public static LaunchOptionParts ParseLaunchOptions(string? text)
    {
        var words = SplitArguments(text);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var at = 0;
        for (; at < words.Count && IsVariable(words[at]); at++)
        {
            var split = words[at].IndexOf('=');
            environment[words[at][..split]] = words[at][(split + 1)..];
        }
        var rest = words.Skip(at).ToList();
        var command = rest.IndexOf(CommandToken);
        return command < 0
            ? new LaunchOptionParts(environment, [], rest)
            : new LaunchOptionParts(environment, rest[..command], rest[(command + 1)..]);
    }

    private static bool IsVariable(string word) =>
        System.Text.RegularExpressions.Regex.IsMatch(word, "^[A-Za-z_][A-Za-z0-9_]*=");

    /// <summary>This app's overrides first, then the player's for other DLLs: "dwmapi=n,b" with "d3d11=n" is "dwmapi=n,b;d3d11=n".</summary>
    internal static string MergeOverrides(string ours, string? theirs)
    {
        if (string.IsNullOrWhiteSpace(theirs))
            return ours;
        var ourDlls = ours.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(e => e.Split('=')[0].Split(',', StringSplitOptions.TrimEntries))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = theirs.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(e => !e.Split('=')[0].Split(',', StringSplitOptions.TrimEntries).Any(ourDlls.Contains));
        return string.Join(';', new[] { ours }.Concat(kept));
    }

    /// <summary>
    /// The prefix format a Proton build writes (CURRENT_PREFIX_VERSION in its proton script), such as "11.0-100" for
    /// both GE-Proton11-12 and Proton Experimental, or "GE-Proton9-27". A prefix's version file holds the same value.
    /// </summary>
    public static string? PrefixVersionOf(ProtonTool tool)
    {
        try
        {
            foreach (var line in File.ReadLines(tool.Script))
            {
                var match = System.Text.RegularExpressions.Regex.Match(line, @"^\s*CURRENT_PREFIX_VERSION\s*=\s*[""']([^""']+)[""']");
                if (match.Success)
                    return match.Groups[1].Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>The version of the Proton that last set up a prefix (its version file); null before the first start.</summary>
    public static string? PrefixVersion(string prefixRoot)
    {
        try
        {
            var file = Path.Combine(prefixRoot, "version");
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The winetricks components installed in a prefix, from the winetricks.log it keeps in pfx.</summary>
    public static IReadOnlySet<string> InstalledComponents(string prefixRoot)
    {
        try
        {
            var log = Path.Combine(prefixRoot, "pfx", "winetricks.log");
            return File.Exists(log)
                ? File.ReadLines(log).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HashSet<string>();
        }
    }

    /// <summary>The Wine of a Proton build (files/bin/wine, or dist/bin/wine in older ones); null when there is none.</summary>
    public static string? WineOf(ProtonTool tool) =>
        new[] { "files", "dist" }.Select(d => Path.Combine(tool.Folder, d, "bin", "wine")).FirstOrDefault(File.Exists);

    /// <summary>
    /// Lets Proton set up a prefix it has not set up yet (no version file): "proton run wineboot -u". Winetricks on a bare
    /// prefix makes it with plain Wine; Proton would then "upgrade" it at the game's first start and put its own DLLs over
    /// what winetricks installed, such as the Visual C++ runtime.
    /// </summary>
    public static ProtonLaunch SetUpPrefix(ProtonTool tool, string prefixRoot, string? steamRoot) =>
        new(tool.Script, ["run", "wineboot", "-u"], new Dictionary<string, string>
        {
            ["STEAM_COMPAT_DATA_PATH"] = prefixRoot,
            ["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = steamRoot ?? prefixRoot,
        }, prefixRoot);

    /// <summary>Whether the Proton brings protonfixes, which umu's winetricks needs.</summary>
    public static bool HasProtonFixes(ProtonTool tool) => Directory.Exists(Path.Combine(tool.Folder, "protonfixes"));

    /// <summary>A program on the PATH, or null.</summary>
    public static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// Winetricks for the game's prefix with this Proton: installs <paramref name="components"/> (such as vcrun2022), or
    /// opens winetricks' own window when there are none. Components go through umu-run when it is there and the Proton
    /// has protonfixes (GE-Proton, proton-cachyos: umu runs winetricks through them, in the Steam Runtime); Valve's
    /// Proton has none, so it, the window (which umu does not open) and every install without umu use winetricks with
    /// the Proton's own Wine.
    /// </summary>
    /// <exception cref="InvalidOperationException">Neither way is there: no umu-run, or no winetricks or no Wine in the Proton.</exception>
    public static ProtonLaunch Winetricks(ProtonTool tool, string prefixRoot, IReadOnlyList<string> components, string? umuRun, string? winetricks)
    {
        var folder = prefixRoot;
        if (components.Count > 0 && umuRun is not null && HasProtonFixes(tool))
        {
            var environment = new Dictionary<string, string>
            {
                ["PROTONPATH"] = tool.Folder,
                ["WINEPREFIX"] = prefixRoot,
                ["GAMEID"] = "0",
            };
            return new ProtonLaunch(umuRun, ["winetricks", .. components], environment, folder);
        }
        if (winetricks is null)
            throw new InvalidOperationException("winetricks is not installed. Install it (or umu-launcher) from your distribution's packages.");
        if (WineOf(tool) is not { } wine)
            throw new InvalidOperationException($"{tool.Name} has no Wine of its own (files/bin/wine). Pick another Proton build.");
        var direct = new Dictionary<string, string>
        {
            ["WINEPREFIX"] = Path.Combine(prefixRoot, "pfx"),
            ["WINE"] = wine,
            ["WINESERVER"] = Path.Combine(Path.GetDirectoryName(wine)!, "wineserver"),
        };
        return new ProtonLaunch(winetricks, components.Count > 0 ? ["-q", .. components] : [], direct, folder);
    }

    /// <summary>Splits start arguments at spaces, keeping "quoted parts" together.</summary>
    public static IReadOnlyList<string> SplitArguments(string? text)
    {
        var parts = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return parts;
        var current = new StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                    parts.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any)
            parts.Add(current.ToString());
        return parts;
    }
}
