using System.Text.RegularExpressions;

namespace UEManager.Core.Stores;

/// <summary>A Steam account on this machine and the launch options it has for one game.</summary>
/// <param name="ConfigFile">The account's localconfig.vdf.</param>
/// <param name="LaunchOptions">The game's launch options in it; empty when it has none.</param>
public sealed record SteamAccountOptions(string AccountId, string? PersonaName, string ConfigFile, string LaunchOptions);

/// <summary>
/// Reads and changes a game's Steam launch options on Linux, where Proton runs the game. UE4SS loads through a proxy
/// DLL (dwmapi.dll) next to the game's exe; Wine uses its own built-in copy of that library unless told otherwise, so the
/// game needs <c>WINEDLLOVERRIDES="dwmapi=n,b" %command%</c>. Steam keeps these per account in
/// userdata/&lt;account&gt;/config/localconfig.vdf. Steam rewrites that file when it exits, so it is only changed while
/// Steam is closed, and a copy of the old file is kept next to it.
/// </summary>
public static partial class SteamLaunchOptions
{
    /// <summary>The DLL UE4SS stands in for, by default.</summary>
    public const string DefaultProxyDll = "dwmapi";

    public const string CommandToken = "%command%";

    /// <summary>Every Steam account on this machine with its launch options for the app.</summary>
    public static IReadOnlyList<SteamAccountOptions> Read(string appId, IEnumerable<string>? steamRoots = null)
    {
        var accounts = new List<SteamAccountOptions>();
        foreach (var root in steamRoots ?? SteamLibrary.SteamRoots())
        {
            var userdata = Path.Combine(root, "userdata");
            if (!Directory.Exists(userdata))
                continue;
            foreach (var account in Directory.GetDirectories(userdata))
            {
                var id = Path.GetFileName(account);
                if (!id.All(char.IsAsciiDigit) || id == "0")
                    continue;
                var file = Path.Combine(account, "config", "localconfig.vdf");
                if (!File.Exists(file) || accounts.Any(a => a.ConfigFile == file))
                    continue;
                try
                {
                    var store = VdfNode.Parse(File.ReadAllText(file)).Child("UserLocalConfigStore");
                    var options = AppNode(store, appId)?.Text("LaunchOptions") ?? "";
                    var persona = store?.Child("friends")?.Child("PersonaName")?.Value
                        ?? store?.Child("friends")?.Child(id)?.Text("name");
                    accounts.Add(new SteamAccountOptions(id, persona, file, options));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                {
                    Log.Warn($"Steam's settings '{file}' could not be read: {ex.Message}");
                }
            }
        }
        return accounts;
    }

    /// <summary>Whether Steam is running; while it runs, it would overwrite a change to its settings.</summary>
    public static bool IsSteamRunning()
    {
        if (OperatingSystem.IsWindows())
            return System.Diagnostics.Process.GetProcessesByName("steam").Length > 0;
        try
        {
            foreach (var folder in Directory.GetDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(folder), out _))
                    continue;
                try
                {
                    var name = File.ReadAllText(Path.Combine(folder, "comm")).Trim();
                    if (name is "steam" or "steamwebhelper")
                        return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return false;
    }

    /// <summary>Whether the options already make Wine load the game's own copy of the proxy DLL.</summary>
    public static bool HasOverride(string options, string dll = DefaultProxyDll) =>
        options.Contains(CommandToken, StringComparison.Ordinal)
        && OverrideList(options) is { } list
        && OverrideEntries(list).Any(e => e.Dlls.Contains(dll, StringComparer.OrdinalIgnoreCase) && e.Mode.StartsWith('n'));

    /// <summary>
    /// The options with the proxy DLL's override in them, keeping everything else the player had: other variables,
    /// other overrides, wrappers such as gamemoderun, and arguments after %command%. Options without %command% are
    /// arguments of the game, and go after it.
    /// </summary>
    public static string WithOverride(string options, string dll = DefaultProxyDll)
    {
        options = options.Trim();
        if (!options.Contains(CommandToken, StringComparison.Ordinal))
            options = options.Length == 0 ? CommandToken : $"{CommandToken} {options}";

        var match = OverrideVariable().Match(options);
        if (!match.Success)
            return $"WINEDLLOVERRIDES=\"{dll}=n,b\" {options}";

        var entries = OverrideEntries(match.Groups["value"].Value)
            .Select(e => (Dlls: e.Dlls.Where(d => !d.Equals(dll, StringComparison.OrdinalIgnoreCase)).ToList(), e.Mode))
            .Where(e => e.Dlls.Count > 0)
            .Select(e => $"{string.Join(',', e.Dlls)}={e.Mode}")
            .Prepend($"{dll}=n,b");
        return options[..match.Index] + $"WINEDLLOVERRIDES=\"{string.Join(';', entries)}\"" + options[(match.Index + match.Length)..];
    }

    /// <summary>The options without the proxy DLL's override; an override list left empty goes too.</summary>
    public static string WithoutOverride(string options, string dll = DefaultProxyDll)
    {
        var match = OverrideVariable().Match(options);
        if (!match.Success)
            return options.Trim();
        var entries = OverrideEntries(match.Groups["value"].Value)
            .Select(e => (Dlls: e.Dlls.Where(d => !d.Equals(dll, StringComparison.OrdinalIgnoreCase)).ToList(), e.Mode))
            .Where(e => e.Dlls.Count > 0)
            .Select(e => $"{string.Join(',', e.Dlls)}={e.Mode}")
            .ToList();
        var replacement = entries.Count == 0 ? "" : $"WINEDLLOVERRIDES=\"{string.Join(';', entries)}\"";
        var result = Regex.Replace(options[..match.Index] + replacement + options[(match.Index + match.Length)..], @"\s{2,}", " ").Trim();
        // Only "%command%" left means the same as no options at all.
        return result == CommandToken ? "" : result;
    }

    /// <summary>
    /// Writes the launch options of the app for one account. Refuses while Steam runs. The old file is kept as
    /// localconfig.vdf.uemm-backup, and the new one is read back before it replaces the old one.
    /// </summary>
    /// <exception cref="InvalidOperationException">Steam is running.</exception>
    /// <exception cref="FormatException">The file is not one this code can safely change.</exception>
    public static void Write(SteamAccountOptions account, string appId, string options, bool checkSteam = true)
    {
        if (checkSteam && IsSteamRunning())
            throw new InvalidOperationException("Close Steam first: it rewrites its settings when it exits, so the change would be lost.");

        var text = File.ReadAllText(account.ConfigFile);
        var root = VdfNode.Parse(text);
        // The file is only changed when writing it out unchanged gives back what Steam wrote; else something in it
        // (such as a comment) would be lost.
        if (!VdfNode.Parse(root.Write()).SameAs(root))
            throw new FormatException($"'{account.ConfigFile}' has a form this app cannot rewrite safely. Set the launch options in Steam.");

        var app = root.Block("UserLocalConfigStore").Block("Software").Block("Valve").Block("Steam").Block("apps").Block(appId);
        app.SetText("LaunchOptions", options);
        var written = root.Write();
        if (AppNode(VdfNode.Parse(written).Child("UserLocalConfigStore"), appId)?.Text("LaunchOptions") != options)
            throw new FormatException("The new launch options did not read back as written; nothing was changed.");

        var backup = account.ConfigFile + ".uemm-backup";
        File.Copy(account.ConfigFile, backup, overwrite: true);
        var temporary = account.ConfigFile + ".uemm-new";
        File.WriteAllText(temporary, written);
        File.Move(temporary, account.ConfigFile, overwrite: true);
        Log.Info($"Steam launch options of app {appId} for account {account.AccountId} set to: {options} (old file kept as {backup}).");
    }

    private static VdfNode? AppNode(VdfNode? store, string appId) =>
        store?.Child("Software")?.Child("Valve")?.Child("Steam")?.Child("apps")?.Child(appId);

    private static string? OverrideList(string options) =>
        OverrideVariable().Match(options) is { Success: true } match ? match.Groups["value"].Value : null;

    /// <summary>Wine's list: entries split by ';', each "dll1,dll2=mode", such as "dwmapi=n,b;d3d11=n".</summary>
    private static IEnumerable<(List<string> Dlls, string Mode)> OverrideEntries(string list) =>
        list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(entry => entry.Split('=', 2))
            .Select(parts => (parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                parts.Length > 1 ? parts[1].Trim() : ""));

    /// <summary>WINEDLLOVERRIDES=... with its value quoted ("..." or '...') or bare up to the next space.</summary>
    [GeneratedRegex("""WINEDLLOVERRIDES=(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s"']*))""")]
    private static partial Regex OverrideVariable();
}
