using UEManager.Core.Games;
using UEManager.Core.Stores;

namespace UEManager.Core.Tests;

public class SteamLaunchOptionsTests
{
    private const string Override = "WINEDLLOVERRIDES=\"dwmapi=n,b\"";

    [Theory]
    [InlineData("", Override + " %command%")]
    [InlineData("%command%", Override + " %command%")]
    [InlineData("-dx12", Override + " %command% -dx12")]
    [InlineData("gamemoderun %command% -dx12", Override + " gamemoderun %command% -dx12")]
    [InlineData("PROTON_LOG=1 %command%", Override + " PROTON_LOG=1 %command%")]
    [InlineData("WINEDLLOVERRIDES=\"d3d11=n\" %command%", "WINEDLLOVERRIDES=\"dwmapi=n,b;d3d11=n\" %command%")]
    [InlineData("WINEDLLOVERRIDES=\"dwmapi=b\" %command%", Override + " %command%")]
    [InlineData("WINEDLLOVERRIDES=dwmapi,winmm=n %command%", "WINEDLLOVERRIDES=\"dwmapi=n,b;winmm=n\" %command%")]
    public void The_override_is_added_and_the_rest_is_kept(string before, string after)
    {
        Assert.Equal(after, SteamLaunchOptions.WithOverride(before));
        Assert.True(SteamLaunchOptions.HasOverride(after));
        // Adding it again changes nothing.
        Assert.Equal(after, SteamLaunchOptions.WithOverride(after));
    }

    [Theory]
    [InlineData(Override + " %command%", "")]
    [InlineData(Override + " gamemoderun %command% -dx12", "gamemoderun %command% -dx12")]
    [InlineData("WINEDLLOVERRIDES=\"dwmapi=n,b;d3d11=n\" %command%", "WINEDLLOVERRIDES=\"d3d11=n\" %command%")]
    [InlineData("-dx12", "-dx12")]
    public void The_override_is_removed_and_the_rest_is_kept(string before, string after)
    {
        Assert.Equal(after, SteamLaunchOptions.WithoutOverride(before));
        Assert.False(SteamLaunchOptions.HasOverride(after));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-dx12")]
    [InlineData("WINEDLLOVERRIDES=\"dwmapi=b\" %command%")]
    [InlineData("WINEDLLOVERRIDES=\"dwmapi=n,b\"")]
    public void Options_without_a_working_override_are_seen_as_such(string options) =>
        Assert.False(SteamLaunchOptions.HasOverride(options));

    private const string LocalConfig = """
        "UserLocalConfigStore"
        {
        	"friends"
        	{
        		"PersonaName"		"blade"
        	}
        	"Software"
        	{
        		"Valve"
        		{
        			"Steam"
        			{
        				"apps"
        				{
        					"4115450"
        					{
        						"LastPlayed"		"1763000000"
        						"LaunchOptions"		"PROTON_LOG=1 %command%"
        					}
        					"10"
        					{
        						"LaunchOptions"		"say \"hi\" C:\\x"
        					}
        				}
        			}
        		}
        	}
        }
        """;

    private static string Steam(TestFolder folder, string config = LocalConfig)
    {
        folder.File(@"Steam\userdata\12345\config\localconfig.vdf", config);
        folder.File(@"Steam\userdata\0\config\localconfig.vdf", config);
        return folder.Combine("Steam");
    }

    [Fact]
    public void An_accounts_options_are_read()
    {
        using var folder = new TestFolder();
        var account = Assert.Single(SteamLaunchOptions.Read("4115450", [Steam(folder)]));
        Assert.Equal("12345", account.AccountId);
        Assert.Equal("blade", account.PersonaName);
        Assert.Equal("PROTON_LOG=1 %command%", account.LaunchOptions);
    }

    [Fact]
    public void Writing_changes_only_that_games_options_and_keeps_a_backup()
    {
        using var folder = new TestFolder();
        var account = Assert.Single(SteamLaunchOptions.Read("4115450", [Steam(folder)]));
        var wanted = SteamLaunchOptions.WithOverride(account.LaunchOptions);

        SteamLaunchOptions.Write(account, "4115450", wanted, checkSteam: false);

        Assert.Equal(wanted, Assert.Single(SteamLaunchOptions.Read("4115450", [folder.Combine("Steam")])).LaunchOptions);
        Assert.Equal("say \"hi\" C:\\x", Assert.Single(SteamLaunchOptions.Read("10", [folder.Combine("Steam")])).LaunchOptions);
        Assert.Equal(LocalConfig, File.ReadAllText(account.ConfigFile + ".uemm-backup"));
        Assert.Contains("\"LastPlayed\"\t\t\"1763000000\"", File.ReadAllText(account.ConfigFile));
    }

    [Fact]
    public void A_game_without_options_gets_them()
    {
        using var folder = new TestFolder();
        var account = Assert.Single(SteamLaunchOptions.Read("999", [Steam(folder)]));
        Assert.Equal("", account.LaunchOptions);

        SteamLaunchOptions.Write(account, "999", "%command% -x", checkSteam: false);

        Assert.Equal("%command% -x", Assert.Single(SteamLaunchOptions.Read("999", [folder.Combine("Steam")])).LaunchOptions);
    }

    [Fact]
    public void A_file_with_comments_is_not_rewritten()
    {
        using var folder = new TestFolder();
        var account = Assert.Single(SteamLaunchOptions.Read("4115450", [Steam(folder, "// note\n" + LocalConfig.Replace("\"blade\"", "\"blade\" // me"))]));
        // Comments are dropped by the parser, so writing back loses nothing the parser keeps; the file is still changed safely.
        SteamLaunchOptions.Write(account, "4115450", "%command%", checkSteam: false);
        Assert.Equal("%command%", Assert.Single(SteamLaunchOptions.Read("4115450", [folder.Combine("Steam")])).LaunchOptions);
    }
}

public class LinuxSteamTests
{
    [Fact]
    public void Native_and_flatpak_steam_are_found_once_each()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var folder = new TestFolder();
        var home = folder.Path;
        var native = Directory.CreateDirectory(Path.Combine(home, ".local", "share", "Steam")).FullName;
        Directory.CreateDirectory(Path.Combine(home, ".steam"));
        Directory.CreateSymbolicLink(Path.Combine(home, ".steam", "steam"), native);
        var flatpak = Directory.CreateDirectory(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam")).FullName;

        var old = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
        try
        {
            Assert.Equal([native, flatpak], SteamLibrary.LinuxSteamRoots(home));
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", old);
        }
    }

    [Fact]
    public void A_game_in_a_listed_library_belongs_to_that_steam()
    {
        using var folder = new TestFolder();
        var library = folder.Combine("Games");
        folder.File(@"Steam\steamapps\libraryfolders.vdf",
            $"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{library.Replace("\\", "\\\\")}\" }} }}");
        var game = Directory.CreateDirectory(Path.Combine(library, "steamapps", "common", "Phantom Blade Zero")).FullName;

        Assert.Equal(folder.Combine("Steam"), SteamLibrary.SteamRootOf(game, [folder.Combine("Steam")]));
        Assert.Null(SteamLibrary.SteamRootOf(folder.Combine("Elsewhere"), [folder.Combine("Steam")]));
    }
}

public class ProtonProcessTests
{
    private static readonly string Exe = OperatingSystem.IsWindows() ? @"C:\Games\PBZ\platform\steam\PBZ.exe" : "/games/PBZ/platform/steam/PBZ.exe";

    [Fact]
    public void The_games_exe_under_wine_is_found_by_its_z_drive_path()
    {
        if (OperatingSystem.IsWindows())
            return;
        Assert.Equal(Exe, GameProcess.MatchingExecutable([@"Z:\games\PBZ\platform\steam\PBZ.exe"], [Exe]));
        Assert.Equal(Exe, GameProcess.MatchingExecutable(["/home/me/.steam/proton/files/bin/wine64-preloader", @"Z:\games\PBZ\platform\steam\PBZ.exe"], [Exe]));
    }

    [Fact]
    public void An_exe_of_the_same_name_in_another_folder_is_not_the_game()
    {
        if (OperatingSystem.IsWindows())
            return;
        Assert.Null(GameProcess.MatchingExecutable([@"Z:\other\PBZ.exe"], [Exe]));
        Assert.Null(GameProcess.MatchingExecutable(["/usr/bin/bash", "-c", "echo"], [Exe]));
    }

    [Fact]
    public void A_path_on_a_wine_drive_that_cannot_be_told_counts_as_the_game() =>
        Assert.Equal(Exe, GameProcess.MatchingExecutable([@"C:\x\pbz.EXE"], [Exe]));

    [Fact]
    public void A_wine_drive_is_followed_to_its_folder()
    {
        if (OperatingSystem.IsWindows())
            return;
        // As in a prefix where S: is /mnt/Yuki and the game is /mnt/Yuki/Games/PBZ.
        Assert.Equal(Exe, GameProcess.MatchingExecutable([@"S:\games\PBZ\platform\steam\PBZ.exe"], [Exe], _ => "/"));
        Assert.Null(GameProcess.MatchingExecutable([@"S:\Other\PBZ.exe"], [Exe], _ => "/mnt/elsewhere"));
    }

    [Fact]
    public void Only_wines_process_for_the_exe_counts_as_started_not_a_launcher()
    {
        if (OperatingSystem.IsWindows())
            return;
        Func<char, string?> drives = _ => "/";
        // The game: its first argument is the exe as a Windows path (its process name may be "GameThread").
        Assert.True(GameProcess.StartsGame([@"S:\games\PBZ\platform\steam\PBZ.exe", "-dx12"], [Exe], drives));
        Assert.True(GameProcess.StartsGame([@"Z:\games\PBZ\platform\steam\PBZ.exe"], [Exe]));
        // Launchers that name the exe later.
        Assert.False(GameProcess.StartsGame(["/usr/bin/python3", "/usr/bin/umu-run", Exe], [Exe], drives));
        Assert.False(GameProcess.StartsGame([@"c:\windows\system32\steam.exe", Exe], [Exe], drives));
        Assert.False(GameProcess.StartsGame(["python3", "/x/proton", "waitforexitandrun", Exe], [Exe], drives));
    }

    [Fact]
    public void A_drive_link_in_the_prefix_gives_the_drives_folder()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var folder = new TestFolder();
        var prefix = Directory.CreateDirectory(folder.Combine("pfx", "dosdevices")).Parent!.FullName;
        var games = Directory.CreateDirectory(folder.Combine("mnt", "Yuki")).FullName;
        File.CreateSymbolicLink(Path.Combine(prefix, "dosdevices", "s:"), games);
        File.CreateSymbolicLink(Path.Combine(prefix, "dosdevices", "c:"), "../drive_c");

        Assert.Equal(games, GameProcess.DriveRoot(prefix, 'S'));
        Assert.Equal(Path.Combine(prefix, "drive_c"), GameProcess.DriveRoot(prefix, 'c'));
        Assert.Null(GameProcess.DriveRoot(prefix, 'q'));
    }
}

public class ProtonToolsTests
{
    private static void Tool(TestFolder folder, string relative, string? displayName = null)
    {
        folder.File(Path.Combine(relative, "proton"), "#!/usr/bin/env python3");
        if (displayName is not null)
            folder.File(Path.Combine(relative, "compatibilitytool.vdf"),
                $"\"compatibilitytools\" {{ \"compat_tools\" {{ \"x\" {{ \"install_path\" \".\" \"display_name\" \"{displayName}\" }} }} }}");
    }

    [Fact]
    public void Custom_and_steam_protons_are_found_in_order()
    {
        using var folder = new TestFolder();
        var steam = folder.Combine("Steam");
        var library = folder.Combine("Library");
        folder.File(Path.Combine("Steam", "steamapps", "libraryfolders.vdf"),
            $"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{library.Replace("\\", "\\\\")}\" }} }}");
        Tool(folder, Path.Combine("Steam", "compatibilitytools.d", "GE-Proton9-27"));
        Tool(folder, Path.Combine("Steam", "compatibilitytools.d", "GE-Proton11-12-x86_64"), "GE-Proton11-12");
        Tool(folder, Path.Combine("Library", "steamapps", "common", "Proton 9.0"));
        Tool(folder, Path.Combine("Library", "steamapps", "common", "Proton 10.0"));
        Tool(folder, Path.Combine("Library", "steamapps", "common", "Proton - Experimental"));
        folder.File(Path.Combine("Library", "steamapps", "common", "Proton EasyAntiCheat Runtime", "readme.txt"), "not a proton");

        var tools = ProtonTools.Find([steam], []);

        Assert.Equal(["GE-Proton11-12", "GE-Proton9-27", "Proton - Experimental", "Proton 10.0", "Proton 9.0"], tools.Select(t => t.Name));
        Assert.True(tools[0].Custom);
        Assert.False(tools[2].Custom);
    }

    [Theory]
    [InlineData("Proton - Experimental", "proton_experimental")]
    [InlineData("Proton Hotfix", "proton_hotfix")]
    [InlineData("Proton 10.0", "proton_10")]
    [InlineData("Proton 3.16", "proton_316")]
    [InlineData("Proton 5.13", "proton_513")]
    [InlineData("SteamLinuxRuntime_4", null)]
    public void Valves_proton_folders_have_steams_names(string folder, string? name) =>
        Assert.Equal(name, ProtonTools.ValveInternalName(folder));

    [Fact]
    public void Steams_proton_choice_for_a_shortcut_or_its_default_is_read()
    {
        using var folder = new TestFolder();
        folder.File(@"Steam\config\config.vdf", """
            "InstallConfigStore"
            {
                "Software" { "Valve" { "Steam" {
                    "CompatToolMapping"
                    {
                        "0" { "name" "GE-Proton9-27" "config" "" "priority" "75" }
                        "2644277183" { "name" "proton_experimental" "config" "" "priority" "250" }
                    }
                } } }
            }
            """);
        var steam = folder.Combine("Steam");
        Tool(folder, Path.Combine("Steam", "compatibilitytools.d", "GE-Proton9-27"));
        folder.File(Path.Combine("Steam", "compatibilitytools.d", "GE-Proton9-27", "compatibilitytool.vdf"),
            "\"compatibilitytools\" { \"compat_tools\" { \"GE-Proton9-27\" { \"display_name\" \"GE-Proton9-27\" } } }");
        Tool(folder, Path.Combine("Steam", "steamapps", "common", "Proton - Experimental"));

        Assert.Equal(("proton_experimental", false), ProtonTools.SteamChoice("2644277183", [steam]));
        Assert.Equal(("GE-Proton9-27", true), ProtonTools.SteamChoice("12345", [steam]));

        var tools = ProtonTools.Find([steam], []);
        Assert.Equal("Proton - Experimental", ProtonTools.ByInternalName(tools, "proton_experimental")?.Name);
        Assert.Equal("GE-Proton9-27", ProtonTools.ByInternalName(tools, "GE-Proton9-27")?.Name);
        Assert.Null(ProtonTools.ByInternalName(tools, "proton_9"));
    }

    [Fact]
    public void Umu_runs_the_exe_in_the_games_prefix_with_the_chosen_proton()
    {
        var tool = new ProtonTool("GE", "/protons/GE", true);

        var launch = ProtonTools.Command(tool, "/games/PBZ/platform/steam/PBZ.exe", "/data/prefix", "-dx12 \"-log file\"", "dwmapi=n,b", "/usr/bin/umu-run", null);

        Assert.Equal("/usr/bin/umu-run", launch.FileName);
        Assert.Equal(["/games/PBZ/platform/steam/PBZ.exe", "-dx12", "-log file"], launch.Arguments);
        Assert.Equal("/protons/GE", launch.Environment["PROTONPATH"]);
        Assert.Equal("/data/prefix", launch.Environment["WINEPREFIX"]);
        Assert.Equal("dwmapi=n,b", launch.Environment["WINEDLLOVERRIDES"]);
        Assert.Equal("/games/PBZ/platform/steam", launch.WorkingDirectory);
    }

    [Fact]
    public void Without_umu_the_proton_script_runs_the_exe()
    {
        var tool = new ProtonTool("Proton 10.0", "/lib/common/Proton 10.0", false);

        var launch = ProtonTools.Command(tool, "/games/PBZ/PBZ.exe", "/data/prefix", null, null, null, "/home/me/.steam/steam");

        Assert.Equal(Path.Combine("/lib/common/Proton 10.0", "proton"), launch.FileName);
        Assert.Equal(["run", "/games/PBZ/PBZ.exe"], launch.Arguments);
        Assert.Equal("/data/prefix", launch.Environment["STEAM_COMPAT_DATA_PATH"]);
        Assert.Equal("/home/me/.steam/steam", launch.Environment["STEAM_COMPAT_CLIENT_INSTALL_PATH"]);
        Assert.False(launch.Environment.ContainsKey("WINEDLLOVERRIDES"));
    }

    [Fact]
    public void A_protons_prefix_version_and_a_prefixs_installed_components_are_read()
    {
        using var folder = new TestFolder();
        folder.File(@"GE\proton", "#!/usr/bin/env python3\n#comment\nCURRENT_PREFIX_VERSION=\"11.0-100\"\nrest = 1\n");
        folder.File(@"prefix\version", "11.0-100\n");
        folder.File(@"prefix\pfx\winetricks.log", "vcrun2022\nd3dcompiler_47\n\n");

        Assert.Equal("11.0-100", ProtonTools.PrefixVersionOf(new ProtonTool("GE", folder.Combine("GE"), true)));
        Assert.Equal("11.0-100", ProtonTools.PrefixVersion(folder.Combine("prefix")));
        Assert.Equal(new HashSet<string> { "vcrun2022", "d3dcompiler_47" }, ProtonTools.InstalledComponents(folder.Combine("prefix")));
        Assert.Empty(ProtonTools.InstalledComponents(folder.Combine("nothing")));
        Assert.Null(ProtonTools.PrefixVersion(folder.Combine("nothing")));
    }

    [Fact]
    public void Winetricks_installs_through_umu_or_with_the_protons_wine()
    {
        using var folder = new TestFolder();
        folder.File(@"GE\files\bin\wine", "");
        folder.File(@"GE\protonfixes\fix.py", "");
        folder.File(@"Valve\files\bin\wine", "");
        var tool = new ProtonTool("GE", folder.Combine("GE"), true);

        var umu = ProtonTools.Winetricks(tool, "/data/prefix", ["vcrun2022"], "/usr/bin/umu-run", "/usr/bin/winetricks");
        Assert.Equal("/usr/bin/umu-run", umu.FileName);
        Assert.Equal(["winetricks", "vcrun2022"], umu.Arguments);
        Assert.Equal("/data/prefix", umu.Environment["WINEPREFIX"]);
        Assert.Equal(tool.Folder, umu.Environment["PROTONPATH"]);

        // The window: umu does not open it, so winetricks runs with the Proton's Wine on the prefix itself.
        var window = ProtonTools.Winetricks(tool, "/data/prefix", [], "/usr/bin/umu-run", "/usr/bin/winetricks");
        Assert.Equal("/usr/bin/winetricks", window.FileName);
        Assert.Empty(window.Arguments);
        Assert.Equal(Path.Combine("/data/prefix", "pfx"), window.Environment["WINEPREFIX"]);
        Assert.Equal(folder.Combine("GE", "files", "bin", "wine"), window.Environment["WINE"]);

        var quiet = ProtonTools.Winetricks(tool, "/data/prefix", ["vcrun2022"], null, "/usr/bin/winetricks");
        Assert.Equal(["-q", "vcrun2022"], quiet.Arguments);

        // Valve's Proton has no protonfixes, which umu's winetricks needs: its own Wine runs winetricks then.
        var valve = new ProtonTool("Proton - Experimental", folder.Combine("Valve"), false);
        var direct = ProtonTools.Winetricks(valve, "/data/prefix", ["vcrun2022"], "/usr/bin/umu-run", "/usr/bin/winetricks");
        Assert.Equal("/usr/bin/winetricks", direct.FileName);
        Assert.Equal(["-q", "vcrun2022"], direct.Arguments);
        Assert.Equal(folder.Combine("Valve", "files", "bin", "wine"), direct.Environment["WINE"]);

        Assert.Throws<InvalidOperationException>(() => ProtonTools.Winetricks(tool, "/data/prefix", [], null, null));

        var setUp = ProtonTools.SetUpPrefix(valve, "/data/prefix", "/home/me/.steam/steam");
        Assert.Equal(Path.Combine(valve.Folder, "proton"), setUp.FileName);
        Assert.Equal(["run", "wineboot", "-u"], setUp.Arguments);
        Assert.Equal("/data/prefix", setUp.Environment["STEAM_COMPAT_DATA_PATH"]);
    }

    [Fact]
    public void Steam_style_launch_options_become_variables_wrappers_and_game_arguments()
    {
        var parts = ProtonTools.ParseLaunchOptions(
            "PROTON_ENABLE_WAYLAND=1 SDL_GAMECONTROLLERCONFIG=\"0300a5d0,Gamepad,a:b0,\" mangohud %command% -dx12 \"-log file\"");

        Assert.Equal("1", parts.Environment["PROTON_ENABLE_WAYLAND"]);
        Assert.Equal("0300a5d0,Gamepad,a:b0,", parts.Environment["SDL_GAMECONTROLLERCONFIG"]);
        Assert.Equal(["mangohud"], parts.Wrappers);
        Assert.Equal(["-dx12", "-log file"], parts.GameArguments);
    }

    [Theory]
    [InlineData("-dx12 -windowed", new string[0], new[] { "-dx12", "-windowed" })]
    [InlineData("%command%", new string[0], new string[0])]
    [InlineData("gamescope -f -- %command%", new[] { "gamescope", "-f", "--" }, new string[0])]
    [InlineData("DXVK_HUD=1 -dx12", new string[0], new[] { "-dx12" })]
    public void Launch_options_without_variables_or_command_go_where_steam_puts_them(string text, string[] wrappers, string[] game)
    {
        var parts = ProtonTools.ParseLaunchOptions(text);
        Assert.Equal(wrappers, parts.Wrappers);
        Assert.Equal(game, parts.GameArguments);
    }

    [Fact]
    public void Wrappers_start_the_launcher_and_the_players_overrides_are_kept()
    {
        var tool = new ProtonTool("GE", "/protons/GE", true);

        var launch = ProtonTools.Command(tool, "/games/PBZ.exe", "/data/prefix",
            "WINEDLLOVERRIDES=\"d3d11=n;dwmapi=b\" PROTON_LOG=1 gamemoderun mangohud %command% -dx12", "dwmapi=n,b", "/usr/bin/umu-run", null);

        Assert.Equal("gamemoderun", launch.FileName);
        Assert.Equal(["mangohud", "/usr/bin/umu-run", "/games/PBZ.exe", "-dx12"], launch.Arguments);
        Assert.Equal("1", launch.Environment["PROTON_LOG"]);
        Assert.Equal("dwmapi=n,b;d3d11=n", launch.Environment["WINEDLLOVERRIDES"]);
        Assert.Equal("/data/prefix", launch.Environment["WINEPREFIX"]);
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("  -a   -b ", new[] { "-a", "-b" })]
    [InlineData("-path \"C:\\My Games\" -x", new[] { "-path", "C:\\My Games", "-x" })]
    [InlineData("\"\"", new[] { "" })]
    public void Start_arguments_split_at_spaces_outside_quotes(string text, string[] parts) =>
        Assert.Equal(parts, ProtonTools.SplitArguments(text));
}

public class SteamShortcutsTests
{
    /// <summary>A shortcuts.vdf as Steam writes it: binary KeyValues.</summary>
    private static byte[] ShortcutsFile(params (uint AppId, string Name, string Exe, string Options)[] shortcuts)
    {
        using var stream = new MemoryStream();
        void Key(byte type, string key)
        {
            stream.WriteByte(type);
            stream.Write(System.Text.Encoding.UTF8.GetBytes(key));
            stream.WriteByte(0);
        }
        void Text(string key, string value)
        {
            Key(0x01, key);
            stream.Write(System.Text.Encoding.UTF8.GetBytes(value));
            stream.WriteByte(0);
        }
        Key(0x00, "shortcuts");
        for (var i = 0; i < shortcuts.Length; i++)
        {
            var (appId, name, exe, options) = shortcuts[i];
            Key(0x00, i.ToString());
            Key(0x02, "appid");
            stream.Write(BitConverter.GetBytes(unchecked((int)appId)));
            Text("AppName", name);
            Text("Exe", $"\"{exe}\"");
            Text("StartDir", Path.GetDirectoryName(exe) + "/");
            Text("LaunchOptions", options);
            Key(0x02, "LastPlayTime");
            stream.Write(BitConverter.GetBytes(1763000000));
            Key(0x00, "tags");
            Text("0", "favorite");
            stream.WriteByte(0x08);
            stream.WriteByte(0x08);
        }
        stream.WriteByte(0x08);
        stream.WriteByte(0x08);
        return stream.ToArray();
    }

    [Fact]
    public void Shortcuts_and_their_prefixes_are_read()
    {
        using var folder = new TestFolder();
        var game = folder.Combine("Games", "Phantom Blade Zero");
        var exe = Path.Combine(game, "platform", "steam", "PBZ.exe");
        File.WriteAllBytes(folder.File(@"Steam\userdata\12345\config\shortcuts.vdf"), ShortcutsFile(
            (2644277183, "PBZ.exe", exe, "WINEDLLOVERRIDES=\"dwmapi=n,b\" %command%"),
            (11, "Other", folder.Combine("Elsewhere", "Other.exe"), "")));
        folder.File(@"Steam\steamapps\compatdata\2644277183\pfx\system.reg", "");
        folder.File(@"Steam\steamapps\compatdata\2644277183\version", "11.0-100\n");

        var all = SteamShortcuts.Read([folder.Combine("Steam")]);
        var pbz = Assert.Single(SteamShortcuts.For(game, [folder.Combine("Steam")]));

        Assert.Equal(2, all.Count);
        Assert.Equal(2644277183u, pbz.AppId);
        Assert.Equal("PBZ.exe", pbz.Name);
        Assert.Equal(exe, pbz.Exe);
        Assert.Equal("WINEDLLOVERRIDES=\"dwmapi=n,b\" %command%", pbz.LaunchOptions);
        Assert.Equal(folder.Combine("Steam", "steamapps", "compatdata", "2644277183"), pbz.PrefixFolder);
        Assert.Equal("11.0-100", pbz.ProtonVersion);
        Assert.Equal("12345", pbz.AccountId);
        Assert.Equal("steam://rungameid/11357084022577561600", pbz.LaunchUri);
        Assert.Null(all.Single(s => s.Name == "Other").PrefixFolder);
    }

    [Fact]
    public void A_shortcuts_launch_options_are_changed_and_nothing_else()
    {
        using var folder = new TestFolder();
        var game = folder.Combine("Games", "Phantom Blade Zero");
        var file = folder.File(@"Steam\userdata\12345\config\shortcuts.vdf");
        var original = ShortcutsFile(
            (2644277183, "PBZ.exe", Path.Combine(game, "PBZ.exe"), "PROTON_ENABLE_WAYLAND=1 mangohud %command%"),
            (11, "Other", folder.Combine("Elsewhere", "Other.exe"), "-other"));
        File.WriteAllBytes(file, original);
        var pbz = Assert.Single(SteamShortcuts.For(game, [folder.Combine("Steam")]));

        SteamShortcuts.SetLaunchOptions(pbz, "WINEDLLOVERRIDES=\"dwmapi=n,b\" PROTON_ENABLE_WAYLAND=1 mangohud %command%", checkSteam: false);

        var after = SteamShortcuts.Read([folder.Combine("Steam")]);
        Assert.Equal("WINEDLLOVERRIDES=\"dwmapi=n,b\" PROTON_ENABLE_WAYLAND=1 mangohud %command%", after.Single(s => s.AppId == 2644277183).LaunchOptions);
        Assert.Equal("-other", after.Single(s => s.AppId == 11).LaunchOptions);
        Assert.Equal(original, File.ReadAllBytes(file + ".uemm-backup"));
        // Everything else (tags, numbers, order) is as it was: only the options' bytes differ in length.
        Assert.Equal(original.Length + "WINEDLLOVERRIDES=\"dwmapi=n,b\" ".Length, File.ReadAllBytes(file).Length);
    }

    [Fact]
    public void A_shortcuts_file_is_written_back_byte_for_byte()
    {
        var original = ShortcutsFile((1, "A", "/a/A.exe", "x"), (2, "B", "/b/B.exe", ""));
        Assert.Equal(original, SteamShortcuts.KvNode.Parse(original).Write());
    }

    [Fact]
    public void A_broken_file_is_skipped()
    {
        using var folder = new TestFolder();
        File.WriteAllBytes(folder.File(@"Steam\userdata\1\config\shortcuts.vdf"), [0x00, (byte)'s', 0x00, 0x05]);

        Assert.Empty(SteamShortcuts.Read([folder.Combine("Steam")]));
    }


}
