using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UEManager.Core.Games;

/// <summary>Finds the running game, so that no file is changed while the game uses it.</summary>
public static class GameProcess
{
    /// <summary>Rights to read a process's exe path, which Windows also gives for a process started as administrator.</summary>
    private const uint QueryLimitedInformation = 0x1000;

    /// <summary>The error OpenProcess gives for a process that has ended.</summary>
    private const int InvalidParameter = 87;

    /// <summary>Whether an executable from the game's exe folder is running.</summary>
    public static bool IsRunning(GameInstall game)
    {
        string[] executables;
        try
        {
            executables = Directory.Exists(game.BinariesPath) ? Directory.GetFiles(game.BinariesPath, "*.exe") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (!OperatingSystem.IsWindows())
            return IsRunningUnderProton(game, executables);
        foreach (var executable in executables)
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
            {
                using (process)
                {
                    var path = PathOf(process.Id, out var error);
                    // Another program of the same name, or one that has just ended.
                    if (path is not null ? !SamePath(path, executable) : error == InvalidParameter)
                        continue;
                    // A path Windows does not tell even so counts as the game, as a change while it runs could break it.
                    Log.Info(path is not null
                        ? $"{game.Profile.DisplayName} is running: {Path.GetFileName(executable)}, process {process.Id} ({path})."
                        : $"{game.Profile.DisplayName} is running: {Path.GetFileName(executable)}, process {process.Id} (its path cannot be read, Windows error {error}, so it counts as the game).");
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// The full path of a process's exe, read with the query Windows allows for most processes, also for one started
    /// as administrator, which the path of its main module does not tell. Null when even that is refused.
    /// </summary>
    internal static string? PathOf(int processId, out int error)
    {
        if (!OperatingSystem.IsWindows())
            return LinuxPathOf(processId, out error);
        using var handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle.IsInvalid)
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }
        var name = new char[32768];
        var size = name.Length;
        if (!QueryFullProcessImageName(handle, 0, name, ref size))
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }
        error = 0;
        return new string(name, 0, size);
    }

    /// <summary>The game process last logged as running, so each one is logged once.</summary>
    private static int _loggedProcess;

    /// <summary>
    /// On Linux the game runs in Wine (Proton). Its process's command line starts with the Windows path of the exe, such
    /// as Z:\home\me\...\PBZ.exe or C:\...\PBZ.exe; a Z: path is the Linux path and must be the game's own, any other
    /// drive cannot be checked and counts as the game, as a change while it runs could break it.
    /// </summary>
    private static bool IsRunningUnderProton(GameInstall game, string[] executables)
    {
        if (executables.Length == 0)
            return false;
        foreach (var (pid, arguments) in LinuxCommandLines())
        {
            var executable = MatchingExecutable(arguments, executables, WineDrives(pid));
            if (executable is null)
                continue;
            // The app asks every few seconds while the game runs, so each process is logged once.
            if (Interlocked.Exchange(ref _loggedProcess, pid) != pid)
                Log.Info($"{game.Profile.DisplayName} is running: {Path.GetFileName(executable)}, process {pid}.");
            return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the game's own process is up, not only a launcher on its way to it. On Linux, umu-run, the proton script
    /// and Proton's steam.exe name the exe in their command lines too (so <see cref="IsRunning"/> already counts them),
    /// but only Wine's process for the game starts with it: its first argument is the exe's Windows path, such as
    /// S:\Games\Phantom Blade Zero\platform\steam\PBZ.exe. (Its process name says nothing: Wine names it after a
    /// thread, such as GameThread.) On Windows the same as IsRunning.
    /// </summary>
    public static bool HasStarted(GameInstall game)
    {
        if (OperatingSystem.IsWindows())
            return IsRunning(game);
        string[] executables;
        try
        {
            executables = Directory.Exists(game.BinariesPath) ? Directory.GetFiles(game.BinariesPath, "*.exe") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return executables.Length > 0
            && LinuxCommandLines().Any(p => StartsGame(p.Arguments, executables, WineDrives(p.Pid)));
    }

    /// <summary>Whether a command line is Wine's process for the game: its first argument is the exe, as a Windows path.</summary>
    internal static bool StartsGame(IReadOnlyList<string> arguments, IReadOnlyList<string> executables, Func<char, string?>? driveRoot = null) =>
        arguments.Count > 0 && IsWindowsPath(arguments[0]) && MatchingExecutable(arguments.Take(1).ToList(), executables, driveRoot) is not null;

    private static bool IsWindowsPath(string argument) =>
        argument.Length > 3 && char.IsAsciiLetter(argument[0]) && argument[1] == ':' && argument[2] == '\\';

    /// <summary>
    /// The exe of <paramref name="executables"/> a command line starts, if it starts one of them. A Windows path is
    /// turned into a Linux one: Z: is the root; another drive is looked up in the process's Wine prefix
    /// (<paramref name="driveRoot"/>), and when that cannot be told the process counts as the game, as a change while
    /// it runs could break it.
    /// </summary>
    internal static string? MatchingExecutable(IReadOnlyList<string> arguments, IReadOnlyList<string> executables, Func<char, string?>? driveRoot = null)
    {
        // Proton's wrappers (wine64-preloader, steam.exe's reaper) put the game's exe in a later argument.
        foreach (var argument in arguments.Take(8))
        {
            var name = argument.Split('\\', '/').LastOrDefault();
            if (string.IsNullOrEmpty(name))
                continue;
            var executable = executables.FirstOrDefault(e => string.Equals(Path.GetFileName(e), name, StringComparison.OrdinalIgnoreCase));
            if (executable is null)
                continue;
            string? linuxPath;
            if (IsWindowsPath(argument) || (argument.Length > 2 && argument[1] == ':'))
            {
                var drive = char.ToLowerInvariant(argument[0]);
                var root = drive == 'z' ? "/" : driveRoot?.Invoke(drive);
                linuxPath = root is null ? null : Path.Combine(root, argument[2..].TrimStart('\\').Replace('\\', '/'));
            }
            else
            {
                linuxPath = argument.StartsWith('/') ? argument : null;
            }
            if (linuxPath is null || SamePath(linuxPath, executable))
                return executable;
        }
        return null;
    }

    /// <summary>
    /// Where a Wine process's drive letters point: its prefix (WINEPREFIX, or Proton's STEAM_COMPAT_DATA_PATH/pfx) has
    /// a link per drive in dosdevices, such as s: → /mnt/Yuki. Read once, when first asked.
    /// </summary>
    private static Func<char, string?> WineDrives(int pid)
    {
        string? prefix = null;
        var read = false;
        return drive =>
        {
            if (!read)
            {
                read = true;
                prefix = WinePrefixOf(pid);
            }
            return prefix is null ? null : DriveRoot(prefix, drive);
        };
    }

    internal static string? DriveRoot(string prefix, char drive)
    {
        try
        {
            var link = new FileInfo(Path.Combine(prefix, "dosdevices", $"{char.ToLowerInvariant(drive)}:"));
            if (link.LinkTarget is not { } target)
                return null;
            return Path.GetFullPath(target, Path.Combine(prefix, "dosdevices"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? WinePrefixOf(int pid)
    {
        try
        {
            var variables = File.ReadAllText($"/proc/{pid}/environ").Split('\0')
                .Select(v => v.Split('=', 2)).Where(v => v.Length == 2)
                .GroupBy(v => v[0]).ToDictionary(g => g.Key, g => g.First()[1]);
            if (variables.TryGetValue("WINEPREFIX", out var prefix) && Directory.Exists(prefix))
                return prefix;
            if (variables.TryGetValue("STEAM_COMPAT_DATA_PATH", out var compat) && Directory.Exists(Path.Combine(compat, "pfx")))
                return Path.Combine(compat, "pfx");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    private static IEnumerable<(int Pid, string[] Arguments)> LinuxCommandLines()
    {
        string[] folders;
        try
        {
            folders = Directory.GetDirectories("/proc");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var folder in folders)
        {
            if (!int.TryParse(Path.GetFileName(folder), out var pid))
                continue;
            string text;
            try
            {
                text = File.ReadAllText(Path.Combine(folder, "cmdline"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if (text.Length > 0)
                yield return (pid, text.Split('\0', StringSplitOptions.RemoveEmptyEntries));
        }
    }

    /// <summary>The exe of a Linux process, from /proc/&lt;id&gt;/exe. Error 3 (no such process) when it has ended.</summary>
    private static string? LinuxPathOf(int processId, out int error)
    {
        try
        {
            var target = new FileInfo($"/proc/{processId}/exe").LinkTarget;
            error = target is null ? 3 : 0;
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex is UnauthorizedAccessException ? 13 : 3;
            return null;
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] name, ref int size);
}
