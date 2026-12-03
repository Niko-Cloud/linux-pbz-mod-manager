using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UEManager.Core;
using UEManager.Core.Games;
using UEManager.Core.Mods;
using UEManager.Core.Storage;
using UEManager.Core.Stores;

namespace PbzModManager.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private static readonly (string, string[])[] ModFilters =
    [
        ("Mod downloads", ["*.zip", "*.7z", "*.rar", "*.pak", "*.utoc", "*.ucas", "*.dll", "*.lua"]),
        ("All files", ["*"]),
    ];

    private readonly AppPaths paths;
    private readonly AppSettings settings;
    private readonly IUiHost host;
    private readonly LinuxSettings linux;
    private readonly HttpClient http = HttpClients.Create($"LinuxPBZModManager/{AppInfo.Version}", TimeSpan.FromMinutes(3));
    private ModManager? manager;
    private Ue4ssRelease? latestUe4ss;
    private CancellationTokenSource? toastTimer;

    public MainViewModel(AppPaths paths, AppSettings settings, IUiHost host, GameProfile profile)
    {
        this.paths = paths;
        this.settings = settings;
        this.host = host;
        Profile = profile;
        linux = LinuxSettings.Load(paths);
        loadUe4ssAtLaunch = linux.LoadUe4ss;
        launchThroughShortcut = linux.LaunchThroughShortcut;
        useUmu = linux.UseUmu;
        launchArguments = linux.Arguments ?? "";
    }

    public GameProfile Profile { get; }

    public string AppName => AppInfo.Name;
    public string AppVersion => "v" + AppInfo.Version;
    public string UpstreamVersionText => "UE MM v" + AppInfo.UpstreamVersion;

    // ── State shared by every page ────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGame), nameof(NeedsSetup), nameof(GameFolder), nameof(StoreLabel), nameof(Ue4ssStatus), nameof(CanLaunch))]
    private GameInstall? game;

    public bool HasGame => Game is not null;
    public bool NeedsSetup => Game is null;
    public string GameFolder => Game?.RootPath ?? "";

    public string StoreLabel => Game?.Store switch
    {
        GameStore.Steam => "Steam",
        GameStore.Epic => "Epic",
        GameStore.Manual => "Chosen by hand",
        _ => "",
    };

    /// <summary>The sidebar's page: 0 Home, 1 Mods, 2 UE4SS, 3 Proton, 4 About.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomePage), nameof(IsModsPage), nameof(IsUe4ssPage), nameof(IsProtonPage), nameof(IsAboutPage))]
    private int selectedPage;

    public bool IsHomePage => SelectedPage == 0;
    public bool IsModsPage => SelectedPage == 1;
    public bool IsUe4ssPage => SelectedPage == 2;
    public bool IsProtonPage => SelectedPage == 3;
    public bool IsAboutPage => SelectedPage == 4;

    // ── Home ─────────────────────────────────────────────────────────────────────

    public string GameName => Profile.DisplayName;

    /// <summary>The overline over the page titles: the game's motto, such as READY YOUR BLADE.</summary>
    public string Motto => (Profile.Motto ?? "Mod manager").ToUpperInvariant();

    public string SidebarTitle => Profile.DisplayName.ToUpperInvariant();

    public string GameStatusText => Game is null ? "Game not found"
        : GameState == GameRunState.Running ? "Game running"
        : GameState == GameRunState.Starting ? "Game starting"
        : "Game connected";

    public bool IsSteamInstall => Game?.Store == GameStore.Steam;

    public string StoreValue => Game?.Store switch
    {
        GameStore.Steam => "Steam",
        GameStore.Epic => "Epic",
        GameStore.Manual => "Folder",
        _ => "None",
    };

    public string StoreNote => Game?.Store switch
    {
        GameStore.Steam => Game.BuildId is { } build ? $"Build {build}" : "Steam library",
        GameStore.Manual => "Chosen by hand",
        _ => "Not found yet",
    };

    public int EnabledCount => Mods.Count(m => m.IsEnabled);

    [ObservableProperty]
    private int unmanagedCount;

    public string Ue4ssValue => Ue4ss is { Installed: true } ? "Installed" : "None";

    public string Ue4ssNote => Ue4ss is { Installed: true } ? InstalledUe4ssVersion ?? "Version not known" : "Not installed";

    public string ProtonValue => !IsSteamInstall && UsesShortcut ? $"Steam shortcut · {ShortcutProton?.Name ?? "Steam's Proton"}"
        : !IsSteamInstall ? SelectedProtonTool?.Name ?? "No Proton found"
        : ProtonAccounts.Any(a => a.IsFixed) ? "Set" : "Not set";

    public string ProtonNote => !IsSteamInstall && UsesShortcut ? (ShortcutHasUe4ss ? "Started by Steam, loads UE4SS" : "Started by Steam")
        : !IsSteamInstall ? (LoadUe4ssAtLaunch ? "Started by this app, loads UE4SS" : "Started by this app")
        : ProtonAccounts.Any(a => a.IsFixed) ? "UE4SS can load" : "Needed for UE4SS";

    private void RefreshHome()
    {
        try
        {
            UnmanagedCount = manager?.UnmanagedFiles().Count ?? 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UnmanagedCount = 0;
        }
        foreach (var name in new[] { nameof(GameStatusText), nameof(IsSteamInstall), nameof(StoreValue), nameof(StoreNote), nameof(EnabledCount),
                     nameof(Ue4ssValue), nameof(Ue4ssNote), nameof(ProtonValue), nameof(ProtonNote), nameof(ModsPath),
                     nameof(ProtonOverline), nameof(OverrideText), nameof(PrefixPath) })
            OnPropertyChanged(name);
    }

    public string ModsPath => Game?.ModsPath ?? "";

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string busyText = "";

    [ObservableProperty]
    private string? toast;

    [ObservableProperty]
    private bool toastIsError;

    /// <summary>The dialog over the window: a <see cref="ConfirmDialogViewModel"/> or an <see cref="InstallReviewViewModel"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog))]
    private ObservableObject? dialog;

    public bool HasDialog => Dialog is not null;

    public async Task StartAsync()
    {
        GameInstall? found = null;
        await RunAsync("Looking for Phantom Blade Zero…", async () => found = await Task.Run(() =>
            GameLocator.Find(Profile, settings.GamePaths.GetValueOrDefault(Profile.Id))));
        if (found is not null)
            Connect(found);
        else
            SetupMessage = SteamLibrary.SteamRoots().Count == 0
                ? "Steam was not found on this computer. Enter the game folder below."
                : "Phantom Blade Zero was not found in your Steam libraries. Enter the game folder below.";
        _ = CheckUe4ssManifestAsync();
        _ = CheckForUpdateAsync(quiet: true);
    }

    private void Connect(GameInstall install)
    {
        try
        {
            manager = new ModManager(install, paths);
        }
        catch (Exception ex)
        {
            Log.Error("The mod list could not be read.", ex);
            ShowToast($"The mod list could not be read: {ex.Message}", error: true);
            return;
        }
        Game = install;
        settings.GamePaths[Profile.Id] = install.RootPath;
        SaveSettings();
        Log.Info($"Game: {install.RootPath} ({install.Store}).");
        RefreshMods();
        RefreshUe4ss();
        RefreshProton();
        RefreshProtonTools();
        RefreshShortcut();
        RefreshHome();
        WatchGame();
    }

    // ── Game setup ───────────────────────────────────────────────────────────────

    [ObservableProperty]
    private string manualPath = "";

    [ObservableProperty]
    private string? setupMessage;

    public string SetupHint =>
        "The folder holds Engine, ProjectPBZ and platform/steam/PBZ.exe, for example ~/.local/share/Steam/steamapps/common/Phantom Blade Zero";

    [RelayCommand]
    private async Task SearchSteam()
    {
        GameInstall? found = null;
        await RunAsync("Searching your Steam libraries…", async () => found = await Task.Run(() => GameLocator.Discover(Profile)));
        if (found is not null)
            Connect(found);
        else
            SetupMessage = SteamLibrary.SteamRoots().Count == 0
                ? "Steam was not found. Enter the game folder by hand."
                : "Steam was found, but Phantom Blade Zero is not installed in any of its libraries. Enter the game folder by hand.";
    }

    [RelayCommand]
    private async Task BrowseGameFolder()
    {
        if (await host.PickFolderAsync("Choose the Phantom Blade Zero folder") is { } folder)
        {
            ManualPath = folder;
            UseManualPath();
        }
    }

    [RelayCommand]
    private void UseManualPath()
    {
        var path = ManualPath.Trim();
        if (path.StartsWith('~'))
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        if (path.Length == 0 || !Directory.Exists(path))
        {
            SetupMessage = "That folder does not exist.";
            return;
        }
        var install = GameLocator.FromFolder(Profile, path);
        if (install is null)
        {
            SetupMessage = "That is not the Phantom Blade Zero folder: it needs Engine, ProjectPBZ and platform/steam/PBZ.exe in it (or one of its parent folders).";
            return;
        }
        SetupMessage = null;
        Connect(install);
    }

    [RelayCommand]
    private void ChangeGameFolder()
    {
        manager = null;
        ManualPath = Game?.RootPath ?? "";
        Game = null;
        SetupMessage = "Choose another folder, or search Steam again.";
        Mods.Clear();
        OnPropertyChanged(nameof(FilteredMods));
        RebuildGroups();
        SelectedPage = 0;
        RefreshHome();
    }

    // ── Launching ────────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task Launch()
    {
        if (Game is not { } game)
            return;
        // A second start would run another copy beside the first (and, outside Steam, in another prefix).
        if (GameState != GameRunState.Idle || await Task.Run(() => GameProcess.IsRunning(game)))
        {
            ShowToast(GameState == GameRunState.Starting
                ? "Phantom Blade Zero is still starting. Give it a moment."
                : "Phantom Blade Zero is already running.", error: true);
            return;
        }
        if (!IsSteamInstall)
        {
            if (UsesShortcut)
                LaunchThroughSteamShortcut();
            else
                await LaunchWithProtonAsync();
            return;
        }
        if (Ue4ss is { Installed: true } && ProtonAccounts.Count > 0 && !ProtonAccounts.Any(a => a.IsFixed))
            ShowToast("UE4SS is installed, but Steam's launch options do not load it yet. See the Proton tab.", error: true);
        try
        {
            Game.Launch(null);
            BeginStarting(null, null);
        }
        catch (Exception ex)
        {
            ShowToast($"The game could not be started: {ex.Message}", error: true);
        }
    }

    // ── Mods ─────────────────────────────────────────────────────────────────────

    public ObservableCollection<ModItemViewModel> Mods { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredMods))]
    private string filter = "";

    public IEnumerable<ModItemViewModel> FilteredMods => Mods.Where(m => m.Matches(Filter.Trim()));

    /// <summary>The shown mods in boxes, one per mod page; a box keeps all its files when one of them matches the filter.</summary>
    public IReadOnlyList<ModGroupViewModel> FilteredGroups { get; private set; } = [];

    /// <summary>Builds the boxes once per change of the list or the filter, so a box keeps its state while shown.</summary>
    private void RebuildGroups()
    {
        FilteredGroups = Mods.GroupBy(m => m.SiteId ?? "id:" + m.Id)
            .Select(g => new ModGroupViewModel(g.Key, g.First().SiteId, g.ToList(), PageOf(g), !linux.CollapsedModPages.Contains(g.Key), RememberExpanded))
            .Where(g => g.Items.Any(m => m.Matches(Filter.Trim())))
            .OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        OnPropertyChanged(nameof(FilteredGroups));
    }

    partial void OnFilterChanged(string value) => RebuildGroups();

    /// <summary>The box's mod page: from a download's name, else a link the player added.</summary>
    private string? PageOf(IEnumerable<ModItemViewModel> items) =>
        items.Select(m => Profile.ModPage(m.Record.SourceFileName)).FirstOrDefault(p => p is not null)
        ?? items.Select(m => m.Record.CatalogPage).FirstOrDefault(p => p is { Length: > 0 });

    private void RememberExpanded(ModGroupViewModel group)
    {
        if (group.IsExpanded)
            linux.CollapsedModPages.Remove(group.Key);
        else if (!linux.CollapsedModPages.Contains(group.Key))
            linux.CollapsedModPages.Add(group.Key);
        linux.Save(paths);
    }

    [RelayCommand]
    private void CollapseAllMods() => SetAllExpanded(false);

    [RelayCommand]
    private void ExpandAllMods() => SetAllExpanded(true);

    private void SetAllExpanded(bool expanded)
    {
        foreach (var group in FilteredGroups)
            group.IsExpanded = expanded;
    }

    /// <summary>A mod whose download's name has no mod number: the player pastes its page, so it gets one like the others.</summary>
    [RelayCommand]
    private async Task AddModPage(ModGroupViewModel group)
    {
        if (manager is null)
            return;
        var ask = new TextInputDialogViewModel($"Mod page of \"{group.Title}\"",
            "Paste the link of the mod's page, such as https://www.nexusmods.com/phantombladezero/mods/444. Other files of that page you install later go into the same box.",
            "https://www.nexusmods.com/phantombladezero/mods/", "Save");
        Dialog = ask;
        var url = await ask.Answer;
        Dialog = null;
        if (url is null)
            return;
        url = url.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            ShowToast("That is not a web link.", error: true);
            return;
        }
        if (await RunAsync("Saving the mod page…", () => Task.Run(() =>
            {
                foreach (var item in group.Items)
                    manager.SetCatalogPage(item.Id, url);
            })))
        {
            RefreshMods();
            ShowToast(ModItemViewModel.NexusNumber(url) is { } number
                ? $"Saved: \"{group.Title}\" is mod #{number}."
                : $"Saved the page of \"{group.Title}\".");
        }
    }

    [RelayCommand]
    private void OpenModPage(ModGroupViewModel group)
    {
        if (group.PageUrl is { } url)
            host.Open(url);
    }

    public string ModsSummary => Mods.Count == 0 ? "No mods yet"
        : $"{Mods.Count} mod{(Mods.Count == 1 ? "" : "s")} · {Mods.Count(m => m.IsEnabled)} on";

    public bool HasNoMods => Mods.Count == 0;

    public bool IsTestingWithoutMods => manager?.OffForTest.Count > 0;

    public string TestButtonText => IsTestingWithoutMods ? "Turn mods back on" : "Test without mods";

    private void RefreshMods()
    {
        Mods.Clear();
        if (manager is not null)
            foreach (var mod in manager.Mods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
                Mods.Add(new ModItemViewModel(mod, SetEnabledAsync));
        OnPropertyChanged(nameof(FilteredMods));
        RebuildGroups();
        OnPropertyChanged(nameof(ModsSummary));
        OnPropertyChanged(nameof(HasNoMods));
        OnPropertyChanged(nameof(IsTestingWithoutMods));
        OnPropertyChanged(nameof(TestButtonText));
        RefreshHome();
    }

    private async Task SetEnabledAsync(ModItemViewModel item, bool enabled)
    {
        var ok = await RunAsync(enabled ? $"Turning on {item.Name}…" : $"Turning off {item.Name}…",
            () => Task.Run(() => manager!.SetEnabled(item.Id, enabled)));
        if (!ok)
            item.Reset(!enabled);
        OnPropertyChanged(nameof(ModsSummary));
        RefreshHome();
    }

    [RelayCommand]
    private async Task AddModFile()
    {
        if (await host.PickFileAsync("Choose a mod download", ModFilters) is { } file)
            await InstallAsync(file);
    }

    [RelayCommand]
    private async Task AddModFolder()
    {
        if (await host.PickFolderAsync("Choose an unpacked mod folder") is { } folder)
            await InstallAsync(folder);
    }

    /// <summary>Installs dropped files one after another.</summary>
    public async Task InstallDroppedAsync(IEnumerable<string> sources)
    {
        foreach (var source in sources)
            await InstallAsync(source);
    }

    private async Task InstallAsync(string source)
    {
        if (manager is null)
        {
            ShowToast("Choose the game folder first.", error: true);
            return;
        }
        InstallPreview? preview = null;
        if (!await RunAsync($"Reading {Path.GetFileName(source)}…", async () => preview = await Task.Run(() => manager.Inspect(source))) || preview is null)
            return;
        using (preview)
        {
            if (preview.ContainsUe4ssRuntime && preview.Packages.Count == 0)
            {
                if (await AskAsync("This is UE4SS", "This download is UE4SS itself, not a mod. Install it as UE4SS?", "Install UE4SS"))
                    await InstallUe4ssFromAsync(source);
                return;
            }
            var review = new InstallReviewViewModel(manager, preview);
            Dialog = review;
            var choice = await review.Answer;
            Dialog = null;
            if (choice is null)
                return;
            ModRecord? installed = null;
            if (await RunAsync($"Installing {choice.Name}…", async () => installed = await Task.Run(() =>
                    manager.Install(preview, choice.Packages, choice.Name, choice.Version, choice.Replace, keepSettings: choice.KeepSettings,
                    ownFolder: choice.OwnFolder, shareFiles: choice.ShareFiles))))
            {
                RefreshMods();
                SelectedPage = 1;
                ShowToast(choice.Replace ? $"Updated \"{installed!.Name}\"." : $"Installed \"{installed!.Name}\".");
                if (installed.NeedsUe4ss && Ue4ss is not { Installed: true })
                    ShowToast($"\"{installed.Name}\" needs UE4SS: install it on the UE4SS tab.", error: true);
            }
        }
    }

    [RelayCommand]
    private async Task Uninstall(ModItemViewModel item)
    {
        if (!await AskAsync($"Uninstall {item.Name}?",
                "Its files are taken out of the game and its copy in the manager's library is deleted. Files the manager did not place stay.",
                "Uninstall", danger: true))
            return;
        ModUninstallResult? result = null;
        if (await RunAsync($"Uninstalling {item.Name}…", async () => result = await Task.Run(() => manager!.Uninstall(item.Id))))
        {
            RefreshMods();
            ShowToast(result!.SettingsBackup is { } backup
                ? $"Uninstalled \"{item.Name}\". Your settings were kept in {backup}."
                : $"Uninstalled \"{item.Name}\".");
        }
    }

    [RelayCommand]
    private void OpenModLibrary(ModItemViewModel item)
    {
        if (manager is not null)
            host.Open(manager.LibraryFolderOf(item.Record));
    }

    [RelayCommand]
    private void OpenModsFolder()
    {
        if (Game is not null)
        {
            Directory.CreateDirectory(Game.ModsPath);
            host.Open(Game.ModsPath);
        }
    }

    [RelayCommand]
    private async Task ToggleTestWithoutMods()
    {
        if (manager is null)
            return;
        if (IsTestingWithoutMods)
        {
            var on = 0;
            if (await RunAsync("Turning mods back on…", async () => on = await Task.Run(manager.TurnBackOn)))
                ShowToast($"{on} mod{(on == 1 ? "" : "s")} turned back on.");
        }
        else
        {
            var off = 0;
            if (await RunAsync("Turning every mod off…", async () => off = await Task.Run(manager.TurnOffForTest)))
                ShowToast($"{off} mod{(off == 1 ? " is" : "s are")} off. Start the game to see whether a problem comes from a mod.");
        }
        RefreshMods();
    }

    // ── UE4SS ────────────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Ue4ssStatus), nameof(Ue4ssInstalled), nameof(Ue4ssButtonText), nameof(Ue4ssLatestText))]
    private Ue4ssRuntime? ue4ss;

    public bool Ue4ssInstalled => Ue4ss is { Installed: true };

    private string? InstalledUe4ssVersion => manager?.InstalledUe4ssVersion ?? Ue4ss?.Version;

    public string Ue4ssStatus => Game is null ? "Choose the game folder first."
        : Ue4ss is { Installed: true } ? $"Installed{(InstalledUe4ssVersion is { } v ? " · " + v : "")}"
        : "Not installed";

    public string Ue4ssLatestText => (latestUe4ss ?? Ue4ssManifest.FixedRelease(Profile)) is { } release
        ? $"Available: {release.Version}{(latestUe4ss is null ? " (built-in, the online list was not reached)" : "")}"
        : "No UE4SS release is known for this game.";

    public string Ue4ssButtonText => !Ue4ssInstalled ? "Download and install"
        : Ue4ssManifest.IsUpdate(InstalledUe4ssVersion, latestUe4ss ?? Ue4ssManifest.FixedRelease(Profile)) ? "Update UE4SS" : "Reinstall UE4SS";

    public string Ue4ssFolder => Game?.BinariesPath ?? "";

    private void RefreshUe4ss()
    {
        Ue4ss = Game is null ? null : Ue4ssRuntime.Detect(Game);
        OnPropertyChanged(nameof(Ue4ssFolder));
        OnPropertyChanged(nameof(ProxyDll));
        OnPropertyChanged(nameof(RecommendedOptions));
        RefreshHome();
    }

    private async Task CheckUe4ssManifestAsync()
    {
        if (Profile.Ue4ssManifestUrls.Count == 0)
            return;
        try
        {
            latestUe4ss = (await Ue4ssManifest.FetchAsync(http, Profile.Ue4ssManifestUrls, Profile.Id))?.Release;
        }
        catch (Exception ex)
        {
            Log.Warn($"The UE4SS list could not be read: {ex.Message}");
        }
        OnPropertyChanged(nameof(Ue4ssLatestText));
        OnPropertyChanged(nameof(Ue4ssButtonText));
    }

    [RelayCommand]
    private async Task DownloadUe4ss()
    {
        if (manager is null || (latestUe4ss ?? Ue4ssManifest.FixedRelease(Profile)) is not { } release)
            return;
        if (!await ConfirmUe4ssChangeAsync())
            return;
        Ue4ssInstallResult? result = null;
        if (await RunAsync("Downloading UE4SS…", async () =>
            {
                var progress = new Progress<double>(share => BusyText = $"Downloading UE4SS… {share:P0}");
                result = await manager.DownloadAndInstallUe4ssAsync(http, release, progress: progress,
                    downloaded: () => BusyText = "Installing UE4SS…");
            }))
            Ue4ssDone(result!);
    }

    [RelayCommand]
    private async Task InstallUe4ssFromFile()
    {
        if (manager is null)
            return;
        if (await host.PickFileAsync("Choose a UE4SS release", [("UE4SS release", ["*.zip", "*.7z"])]) is { } file)
            await InstallUe4ssFromAsync(file);
    }

    private async Task InstallUe4ssFromAsync(string package)
    {
        if (!await ConfirmUe4ssChangeAsync())
            return;
        Ue4ssInstallResult? result = null;
        if (await RunAsync("Installing UE4SS…", async () => result = await Task.Run(() => manager!.InstallUe4ss(package))))
            Ue4ssDone(result!);
    }

    private void Ue4ssDone(Ue4ssInstallResult result)
    {
        RefreshUe4ss();
        RefreshMods();
        var fixedSomewhere = ProtonAccounts.Any(a => a.IsFixed);
        ShowToast((result.Updated ? "UE4SS updated." : "UE4SS installed.")
            + (fixedSomewhere ? "" : " Now set the Proton launch option on the Proton tab."));
        if (!fixedSomewhere)
            SelectedPage = 3;
    }

    private async Task<bool> ConfirmUe4ssChangeAsync()
    {
        var cpp = manager is null ? [] : ModTypes.BuiltForOneUe4ss(manager.Mods).Select(m => $"\"{m.Name}\"").ToList();
        return cpp.Count == 0 || await AskAsync("C++ mods and UE4SS",
            $"{string.Join(", ", cpp)} {(cpp.Count == 1 ? "is a C++ mod" : "are C++ mods")}. A C++ mod is built for one UE4SS build and may not load with another until its author updates it.",
            "Install UE4SS");
    }

    [RelayCommand]
    private async Task RemoveUe4ss()
    {
        if (manager is null)
            return;
        var preview = manager.PreviewUe4ssRemoval();
        var mods = preview.DisabledMods.Count == 0 ? ""
            : $"\n\nThese mods need it and will be turned off: {string.Join(", ", preview.DisabledMods.Select(m => m.Name))}.";
        if (!await AskAsync("Remove UE4SS?", $"{preview.Paths.Count} files and folders of UE4SS are taken out of the game.{mods}", "Remove", danger: true))
            return;
        if (await RunAsync("Removing UE4SS…", () => Task.Run(() => manager.RemoveUe4ss())))
        {
            RefreshUe4ss();
            RefreshMods();
            ShowToast("UE4SS removed. You can also remove the Proton launch option now.");
        }
    }

    [RelayCommand]
    private void OpenUe4ssLog()
    {
        if (Ue4ss is { } runtime && File.Exists(runtime.LogPath))
            host.Open(runtime.LogPath);
        else
            ShowToast("There is no UE4SS.log yet: it is written when the game starts with UE4SS.", error: true);
    }

    [RelayCommand]
    private void OpenUe4ssFolder()
    {
        if (Game is not null && Directory.Exists(Game.BinariesPath))
            host.Open(Game.BinariesPath);
    }

    // ── Proton ───────────────────────────────────────────────────────────────────

    public ObservableCollection<ProtonAccountViewModel> ProtonAccounts { get; } = [];

    [ObservableProperty]
    private bool steamRunning;

    public bool HasNoAccounts => ProtonAccounts.Count == 0;

    /// <summary>The DLL UE4SS stands in for: the one in the game's exe folder, else dwmapi.</summary>
    public string ProxyDll => Game is not null && !File.Exists(Path.Combine(Game.BinariesPath, "dwmapi.dll"))
        && File.Exists(Path.Combine(Game.BinariesPath, "xinput1_3.dll")) ? "xinput1_3" : SteamLaunchOptions.DefaultProxyDll;

    public string RecommendedOptions => $"WINEDLLOVERRIDES=\"{ProxyDll}=n,b\" %command%";

    /// <summary>The override alone, as this app sets it when it starts the game itself.</summary>
    public string OverrideText => $"WINEDLLOVERRIDES=\"{ProxyDll}=n,b\"";

    public string ProtonOverline => IsSteamInstall ? "STEAM LAUNCH OPTION" : "LAUNCH WITHOUT STEAM";

    [RelayCommand]
    private void RefreshProton()
    {
        ProtonAccounts.Clear();
        if (Profile.SteamAppId is { Length: > 0 } appId)
            foreach (var account in SteamLaunchOptions.Read(appId))
                ProtonAccounts.Add(new ProtonAccountViewModel(account, ProxyDll));
        SteamRunning = SteamLaunchOptions.IsSteamRunning();
        OnPropertyChanged(nameof(HasNoAccounts));
        RefreshHome();
    }

    [RelayCommand]
    private Task ApplyProtonFix(ProtonAccountViewModel account) =>
        WriteLaunchOptionsAsync(account, SteamLaunchOptions.WithOverride(account.Account.LaunchOptions, ProxyDll), "The launch option is set.");

    [RelayCommand]
    private Task RemoveProtonFix(ProtonAccountViewModel account) =>
        WriteLaunchOptionsAsync(account, SteamLaunchOptions.WithoutOverride(account.Account.LaunchOptions, ProxyDll), "The launch option was removed.");

    private async Task WriteLaunchOptionsAsync(ProtonAccountViewModel account, string options, string done)
    {
        if (SteamLaunchOptions.IsSteamRunning())
        {
            SteamRunning = true;
            if (!await AskAsync("Steam is running",
                    "Steam saves its settings when it exits, which would undo this change. Close Steam now? It can be started again right after.",
                    "Close Steam"))
                return;
            if (!await RunAsync("Closing Steam…", CloseSteamAsync))
                return;
        }
        if (await RunAsync("Saving the launch options…", () => Task.Run(() => SteamLaunchOptions.Write(account.Account, Profile.SteamAppId!, options))))
        {
            RefreshProton();
            ShowToast($"{done} Start Steam again; Phantom Blade Zero's Properties show: {(options.Length == 0 ? "(none)" : options)}");
        }
    }

    /// <summary>Asks Steam to exit and waits up to 30 seconds for it.</summary>
    private async Task CloseSteamAsync()
    {
        foreach (var (file, args) in new[] { ("steam", "-shutdown"), ("flatpak", "run com.valvesoftware.Steam -shutdown") })
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                break;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        }
        for (var i = 0; i < 60 && SteamLaunchOptions.IsSteamRunning(); i++)
            await Task.Delay(500);
        SteamRunning = SteamLaunchOptions.IsSteamRunning();
        if (SteamRunning)
            throw new InvalidOperationException("Steam did not close. Close it from its menu (Steam → Exit) and try again.");
    }

    [RelayCommand]
    private async Task CopyRecommended()
    {
        await host.CopyAsync(RecommendedOptions);
        ShowToast("Copied. In Steam: Phantom Blade Zero → Properties → General → Launch options.");
    }

    // ── Launching without Steam ──────────────────────────────────────────────────

    public ObservableCollection<UEManager.Core.Stores.ProtonTool> ProtonToolList { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProtonValue), nameof(CanLaunchWithProton))]
    private UEManager.Core.Stores.ProtonTool? selectedProtonTool;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunchWithProton))]
    private string executablePath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchOptionsPreview), nameof(HasLaunchOptionsPreview))]
    private string launchArguments;

    /// <summary>How the launch options are read, as a line under the box: variables, wrappers, game arguments.</summary>
    public string? LaunchOptionsPreview
    {
        get
        {
            var parts = UEManager.Core.Stores.ProtonTools.ParseLaunchOptions(LaunchArguments);
            var lines = new List<string>();
            if (parts.Environment.Count > 0)
                lines.Add("Variables: " + string.Join(", ", parts.Environment.Keys));
            if (parts.Wrappers.Count > 0)
                lines.Add("Runs through: " + string.Join(' ', parts.Wrappers));
            if (parts.GameArguments.Count > 0)
                lines.Add("Game gets: " + string.Join(' ', parts.GameArguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
            return lines.Count == 0 ? null : string.Join("   ·   ", lines);
        }
    }

    public bool HasLaunchOptionsPreview => LaunchOptionsPreview is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProtonNote))]
    private bool loadUe4ssAtLaunch;

    [ObservableProperty]
    private bool useUmu;

    public string? UmuRun { get; } = UEManager.Core.Stores.ProtonTools.FindUmuRun();

    public bool HasUmu => UmuRun is not null;

    public bool HasNoProtonTools => ProtonToolList.Count == 0;

    public bool CanLaunchWithProton => SelectedProtonTool is not null && File.Exists(ExecutablePath) && GameState == GameRunState.Idle;

    /// <summary>This app's own prefix for the game, made by Proton at the first start.</summary>
    private string OwnPrefix => Path.Combine(paths.Root, "prefixes", Profile.Id);

    /// <summary>The prefix the game starts in: the chosen one, else this app's own.</summary>
    public string PrefixPath => UsesShortcut && GameShortcut?.PrefixFolder is { } steamPrefix ? steamPrefix : SelectedPrefix?.Folder ?? OwnPrefix;

    /// <summary>Where the game's Wine prefix can be: this app's own, a Steam shortcut's, or a folder chosen by hand.</summary>
    public ObservableCollection<PrefixChoice> PrefixChoices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrefixPath), nameof(PrefixWarning), nameof(HasPrefixWarning))]
    private PrefixChoice? selectedPrefix;

    partial void OnSelectedPrefixChanged(PrefixChoice? value)
    {
        SaveLinux();
        RefreshRuntimes();
    }

    partial void OnSelectedProtonToolChanged(UEManager.Core.Stores.ProtonTool? value)
    {
        SaveLinux();
        OnPropertyChanged(nameof(PrefixWarning));
        OnPropertyChanged(nameof(HasPrefixWarning));
    }

    /// <summary>Shown when the chosen prefix was made by another Proton than the chosen one.</summary>
    public string? PrefixWarning => SelectedPrefix?.Version is { } made && SelectedProtonTool is { } tool && !SameProton(made, tool)
        ? $"This prefix was set up in format {made}; {tool.Name} uses {UEManager.Core.Stores.ProtonTools.PrefixVersionOf(tool)}. Starting it with {tool.Name} converts it, and Steam may convert it back when you start the shortcut. Pick a Proton of the same format in both to keep it steady."
        : null;

    public bool HasPrefixWarning => PrefixWarning is not null;

    /// <summary>
    /// Whether a prefix's version file matches the prefix format this Proton writes (its CURRENT_PREFIX_VERSION): "11.0-100"
    /// is GE-Proton11-12 and Proton Experimental alike, so a name says nothing. Unknown counts as the same.
    /// </summary>
    private static bool SameProton(string version, UEManager.Core.Stores.ProtonTool tool) =>
        UEManager.Core.Stores.ProtonTools.PrefixVersionOf(tool) is not { } writes
        || string.Equals(writes, version, StringComparison.OrdinalIgnoreCase);

    private static string SafeRead(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private void RefreshPrefixChoices()
    {
        PrefixChoices.Clear();
        PrefixChoices.Add(new PrefixChoice("This app's own prefix", OwnPrefix, null));
        if (Game is not null)
        {
            // Steam shortcuts to this game that have been started with Proton; the one for the chosen exe first.
            foreach (var shortcut in SteamShortcuts.For(Game.RootPath)
                         .Where(s => s.PrefixFolder is not null)
                         .OrderBy(s => string.Equals(s.Exe, ExecutablePath, StringComparison.Ordinal) ? 0 : 1))
                PrefixChoices.Add(new PrefixChoice($"Steam shortcut \"{shortcut.Name}\"", shortcut.PrefixFolder!, shortcut.ProtonVersion));
        }
        if (linux.PrefixFolder is { } chosen && PrefixChoices.All(c => c.Folder != chosen) && Directory.Exists(chosen))
            PrefixChoices.Add(new PrefixChoice("Chosen folder", chosen, ReadPrefixVersion(chosen)));
        SelectedPrefix = PrefixChoices.FirstOrDefault(c => c.Folder == linux.PrefixFolder) ?? PrefixChoices[0];
    }

    private static string? ReadPrefixVersion(string folder) =>
        File.Exists(Path.Combine(folder, "version")) ? SafeRead(Path.Combine(folder, "version")).Trim() : null;

    [RelayCommand]
    private async Task BrowsePrefix()
    {
        if (await host.PickFolderAsync("Choose a Wine prefix folder (the one that holds pfx)") is not { } folder)
            return;
        // The pfx folder itself was picked: its parent is the prefix folder Proton wants.
        if (Path.GetFileName(folder) == "pfx")
            folder = Path.GetDirectoryName(folder)!;
        var choice = PrefixChoices.FirstOrDefault(c => c.Folder == folder);
        if (choice is null)
        {
            choice = new PrefixChoice("Chosen folder", folder, ReadPrefixVersion(folder));
            PrefixChoices.Add(choice);
        }
        SelectedPrefix = choice;
    }

    private string? DefaultExecutable => Game?.FindShippingExecutable();

    private void RefreshProtonTools()
    {
        ProtonToolList.Clear();
        foreach (var tool in UEManager.Core.Stores.ProtonTools.Find())
            ProtonToolList.Add(tool);
        var wanted = linux;
        var proton = ProtonToolList.FirstOrDefault(t => t.Folder == wanted.ProtonFolder) ?? ProtonToolList.FirstOrDefault();
        var exe = wanted.ExecutablePath is { } chosen && File.Exists(chosen) ? chosen : DefaultExecutable ?? "";
        loadingLinux = true;
        SelectedProtonTool = proton;
        ExecutablePath = exe;
        RefreshPrefixChoices();
        loadingLinux = false;
        OnPropertyChanged(nameof(HasNoProtonTools));
    }

    partial void OnExecutablePathChanged(string value) => SaveLinux();
    partial void OnLaunchArgumentsChanged(string value) => SaveLinux();
    partial void OnLoadUe4ssAtLaunchChanged(bool value) => SaveLinux();
    partial void OnUseUmuChanged(bool value) => SaveLinux();

    /// <summary>True while the saved choices are put back, so that putting them back does not save half of them.</summary>
    private bool loadingLinux;

    private void SaveLinux()
    {
        if (Game is null || loadingLinux)
            return;
        linux.PrefixFolder = SelectedPrefix is null || SelectedPrefix.Folder == OwnPrefix ? null : SelectedPrefix.Folder;
        linux.ProtonFolder = SelectedProtonTool?.Folder;
        linux.ExecutablePath = ExecutablePath == DefaultExecutable ? null : ExecutablePath;
        linux.Arguments = string.IsNullOrWhiteSpace(LaunchArguments) ? null : LaunchArguments.Trim();
        linux.LoadUe4ss = LoadUe4ssAtLaunch;
        linux.UseUmu = UseUmu;
        linux.Save(paths);
    }

    [RelayCommand]
    private async Task BrowseExecutable()
    {
        if (await host.PickFileAsync("Choose the game's exe", [("Windows programs", ["*.exe"]), ("All files", ["*"])]) is { } file)
            ExecutablePath = file;
    }

    [RelayCommand]
    private void ResetExecutable() => ExecutablePath = DefaultExecutable ?? "";

    [RelayCommand]
    private void RescanProtonTools() => RefreshProtonTools();

    [RelayCommand]
    private void OpenPrefix()
    {
        Directory.CreateDirectory(PrefixPath);
        host.Open(PrefixPath);
    }

    [RelayCommand]
    private Task LaunchWithProton() => LaunchWithProtonAsync();

    /// <summary>
    /// Starts the exe with the chosen Proton, in the game's own prefix, with UE4SS's DLL override when wanted. Its output
    /// goes to logs/proton-*.log; a start that ends at once is reported with that log.
    /// </summary>
    private async Task LaunchWithProtonAsync()
    {
        if (SelectedProtonTool is not { } tool)
        {
            SelectedPage = 3;
            ShowToast("No Proton build was found. Install one (GE-Proton, or Proton from Steam), then press Rescan on the Proton page.", error: true);
            return;
        }
        if (!File.Exists(ExecutablePath))
        {
            SelectedPage = 3;
            ShowToast("Choose the game's exe on the Proton page first.", error: true);
            return;
        }
        if (SelectedPrefix?.Version is { } made && !SameProton(made, tool))
            Log.Warn($"The prefix '{PrefixPath}' was made by Proton {made}; starting it with {tool.Name} updates it to that build.");
        Directory.CreateDirectory(PrefixPath);
        Directory.CreateDirectory(paths.LogsDir);
        var log = Path.Combine(paths.LogsDir, $"proton-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var launch = UEManager.Core.Stores.ProtonTools.Command(tool, ExecutablePath, PrefixPath, LaunchArguments,
            LoadUe4ssAtLaunch ? $"{ProxyDll}=n,b" : null, UseUmu ? UmuRun : null, SteamLibrary.SteamRoots().FirstOrDefault());

        // sh writes the output to the log and gets out of the way; "$0" is the log, "$@" the command.
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = launch.WorkingDirectory };
        foreach (var part in new[] { "-c", "exec \"$@\" >>\"$0\" 2>&1", log, launch.FileName }.Concat(launch.Arguments))
            start.ArgumentList.Add(part);
        foreach (var (name, value) in launch.Environment)
            start.Environment[name] = value;
        Log.Info($"Starting {Path.GetFileName(ExecutablePath)} with {tool.Name}{(UseUmu && UmuRun is not null ? " through umu-run" : "")}: "
            + $"{launch.FileName} {string.Join(' ', launch.Arguments)} ({string.Join(", ", launch.Environment.Select(e => $"{e.Key}={e.Value}"))}); output in '{log}'.");
        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowToast($"The game could not be started: {ex.Message}", error: true);
            return;
        }
        BeginStarting(process, log);
        await Task.CompletedTask;
    }

    // ── Starting through the game's Steam shortcut ───────────────────────────────

    /// <summary>The Steam shortcut ("Add a Non-Steam Game") that starts this copy: the one for the chosen exe first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcut), nameof(UsesShortcut), nameof(ShortcutTitle), nameof(ShortcutOptions),
        nameof(ShortcutHasUe4ss), nameof(ShortcutMissesUe4ss), nameof(UsesAppProton))]
    private SteamShortcut? gameShortcut;

    /// <summary>Start through the shortcut: Steam then starts the game exactly as its Play button does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesShortcut), nameof(UsesAppProton))]
    private bool launchThroughShortcut;

    partial void OnLaunchThroughShortcutChanged(bool value)
    {
        linux.LaunchThroughShortcut = value;
        if (Game is not null)
            linux.Save(paths);
        OnPropertyChanged(nameof(StartWithApp));
        OnPropertyChanged(nameof(PrefixPath));
        OnPropertyChanged(nameof(RuntimeToolText));
        RefreshRuntimes();
        OnPropertyChanged(nameof(ProtonNote));
        OnPropertyChanged(nameof(ProtonValue));
    }

    public bool HasShortcut => GameShortcut is not null;

    /// <summary>The Proton Steam starts the shortcut with: its Compatibility setting, else Steam's default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutProtonText), nameof(RuntimeToolText))]
    private UEManager.Core.Stores.ProtonTool? shortcutProton;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutProtonText))]
    private string shortcutProtonSource = "";

    public string ShortcutProtonText => ShortcutProton?.Name ?? ShortcutProtonSource switch
    {
        "" => "not set in Steam",
        var name => $"{name} (not installed here)",
    };

    /// <summary>The Proton the prefix runtimes install with: Steam's for the shortcut in that mode, else the one picked here.</summary>
    private UEManager.Core.Stores.ProtonTool? RuntimeTool => UsesShortcut ? ShortcutProton ?? SelectedProtonTool : SelectedProtonTool;

    public string RuntimeToolText => RuntimeTool is { } tool
        ? $"Installs into {(UsesShortcut ? "the shortcut's" : "the chosen")} prefix with {tool.Name}{(UsesShortcut && ShortcutProton is not null ? ", the Proton Steam uses for it" : "")}."
        : "Pick a Proton build first.";

    private void RefreshShortcutProton()
    {
        ShortcutProton = null;
        ShortcutProtonSource = "";
        if (GameShortcut is not { } shortcut || UEManager.Core.Stores.ProtonTools.SteamChoice(shortcut.AppId.ToString()) is not { } choice)
            return;
        ShortcutProton = UEManager.Core.Stores.ProtonTools.ByInternalName(ProtonToolList, choice.Name);
        ShortcutProtonSource = choice.IsDefault ? $"{choice.Name}, Steam's default" : choice.Name;
        ShortcutProtonIsDefault = choice.IsDefault;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutProtonHint))]
    private bool shortcutProtonIsDefault;

    public string ShortcutProtonHint => ShortcutProtonIsDefault
        ? "Steam's default for all games. To pick one for this shortcut: Steam → right-click the shortcut → Properties → Compatibility."
        : "Set in Steam: right-click the shortcut → Properties → Compatibility.";

    public bool UsesShortcut => GameShortcut is not null && LaunchThroughShortcut;

    /// <summary>This app starts the game with its own choice of Proton (no shortcut, or the player chose so).</summary>
    public bool UsesAppProton => !UsesShortcut;

    public bool StartWithApp
    {
        get => !LaunchThroughShortcut;
        set => LaunchThroughShortcut = !value;
    }

    public string ShortcutTitle => GameShortcut is { } s ? $"Through the Steam shortcut \"{s.Name}\"" : "";

    public string ShortcutOptions => GameShortcut is { LaunchOptions.Length: > 0 } s ? s.LaunchOptions : "(none)";

    public bool ShortcutHasUe4ss => GameShortcut is { } s && SteamLaunchOptions.HasOverride(s.LaunchOptions, ProxyDll);

    public bool ShortcutMissesUe4ss => GameShortcut is not null && !ShortcutHasUe4ss;

    private void RefreshShortcut()
    {
        GameShortcut = Game is null ? null
            : SteamShortcuts.For(Game.RootPath)
                .OrderBy(s => string.Equals(s.Exe, ExecutablePath, StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(s => s.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(s.Exe).Equals(Game.FindShippingExecutable() is { } e ? Path.GetFileName(e) : "", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .FirstOrDefault();
        RefreshShortcutProton();
        OnPropertyChanged(nameof(StartWithApp));
        OnPropertyChanged(nameof(PrefixPath));
        OnPropertyChanged(nameof(ProtonValue));
        OnPropertyChanged(nameof(ProtonNote));
        OnPropertyChanged(nameof(RuntimeToolText));
        RefreshRuntimes();
    }

    private void LaunchThroughSteamShortcut()
    {
        var shortcut = GameShortcut!;
        if (Ue4ss is { Installed: true } && !ShortcutHasUe4ss)
            ShowToast($"UE4SS is installed, but the shortcut's launch options don't load it. See the Proton page.", error: true);
        try
        {
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(shortcut.LaunchUri);
            Process.Start(start)?.Dispose();
            Log.Info($"Starting {Profile.DisplayName} through the Steam shortcut \"{shortcut.Name}\" ({shortcut.LaunchUri}).");
            BeginStarting(null, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowToast($"Steam could not be asked to start the game: {ex.Message}", error: true);
        }
    }

    [RelayCommand]
    private Task AddUe4ssToShortcut() =>
        WriteShortcutOptionsAsync(SteamLaunchOptions.WithOverride(GameShortcut!.LaunchOptions, ProxyDll), "UE4SS is now loaded when Steam starts the shortcut.");

    [RelayCommand]
    private Task RemoveUe4ssFromShortcut() =>
        WriteShortcutOptionsAsync(SteamLaunchOptions.WithoutOverride(GameShortcut!.LaunchOptions, ProxyDll), "The shortcut no longer loads UE4SS.");

    private async Task WriteShortcutOptionsAsync(string options, string done)
    {
        if (GameShortcut is not { } shortcut || !await SteamClosedAsync())
            return;
        if (await RunAsync("Saving the shortcut's launch options…", () => Task.Run(() => SteamShortcuts.SetLaunchOptions(shortcut, options))))
        {
            RefreshShortcut();
            ShowToast($"{done} Start Steam again before launching.");
        }
    }

    /// <summary>Steam rewrites its settings when it exits: it must be closed first. Offers to close it.</summary>
    private async Task<bool> SteamClosedAsync()
    {
        if (!SteamLaunchOptions.IsSteamRunning())
            return true;
        SteamRunning = true;
        if (!await AskAsync("Steam is running",
                "Steam saves its settings when it exits, which would undo this change. Close Steam now? It can be started again right after.",
                "Close Steam"))
            return false;
        return await RunAsync("Closing Steam…", CloseSteamAsync);
    }

    // ── Prefix runtimes: Visual C++ and the like, through winetricks ─────────────

    /// <summary>Runtimes Windows games often need and Proton does not bring, installed with one click.</summary>
    public ObservableCollection<RuntimeItemViewModel> Runtimes { get; } =
    [
        new("vcrun2022", "Visual C++ 2015–2022", "Microsoft's C++ runtime (x86 and x64). The usual answer to \"VCRUNTIME140.dll was not found\"."),
        new("d3dcompiler_47", "DirectX shader compiler", "d3dcompiler_47, for games and tools that compile shaders themselves."),
    ];

    public string? Winetricks { get; } = UEManager.Core.Stores.ProtonTools.FindOnPath("winetricks");

    public bool CanOpenWinetricks => Winetricks is not null;

    private void RefreshRuntimes()
    {
        var installed = UEManager.Core.Stores.ProtonTools.InstalledComponents(PrefixPath);
        foreach (var runtime in Runtimes)
            runtime.IsInstalled = installed.Contains(runtime.Component);
    }

    /// <summary>Refuses a change of the prefix while the game uses it: Wine keeps the prefix open while it runs.</summary>
    private async Task<bool> PrefixIsFreeAsync()
    {
        if (Game is { } game && (GameState != GameRunState.Idle || await Task.Run(() => GameProcess.IsRunning(game))))
        {
            ShowToast("Close Phantom Blade Zero first: the prefix can't be changed while the game runs.", error: true);
            return false;
        }
        if (RuntimeTool is null)
        {
            ShowToast("Pick a Proton build on the Proton page first.", error: true);
            return false;
        }
        return true;
    }

    [RelayCommand]
    private async Task InstallRuntime(RuntimeItemViewModel runtime)
    {
        if (!await PrefixIsFreeAsync())
            return;
        UEManager.Core.Stores.ProtonLaunch command;
        try
        {
            command = UEManager.Core.Stores.ProtonTools.Winetricks(RuntimeTool!, PrefixPath, [runtime.Component], UseUmu ? UmuRun : null, Winetricks);
        }
        catch (InvalidOperationException ex)
        {
            ShowToast(ex.Message, error: true);
            return;
        }
        Directory.CreateDirectory(PrefixPath);
        var log = Path.Combine(paths.LogsDir, $"winetricks-{runtime.Component}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var exit = -1;
        if (!await RunAsync($"Installing {runtime.Label} in the Wine prefix… This can take a few minutes.", async () =>
            {
                await SetUpPrefixAsync(log);
                BusyText = $"Installing {runtime.Label} in the Wine prefix… This can take a few minutes.";
                using var process = StartLogged(command, log);
                await process.WaitForExitAsync();
                exit = process.ExitCode;
            }))
            return;
        RefreshRuntimes();
        if (runtime.IsInstalled)
            ShowToast($"{runtime.Label} is installed in the prefix.");
        else
            ShowToast($"{runtime.Label} was not installed (code {exit}). See {log}.", error: true);
    }

    [RelayCommand]
    private async Task OpenWinetricks()
    {
        if (!await PrefixIsFreeAsync())
            return;
        try
        {
            var command = UEManager.Core.Stores.ProtonTools.Winetricks(RuntimeTool!, PrefixPath, [], null, Winetricks);
            var log = Path.Combine(paths.LogsDir, $"winetricks-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            Directory.CreateDirectory(PrefixPath);
            if (!await RunAsync("Setting up the Wine prefix…", () => SetUpPrefixAsync(log)))
                return;
            StartLogged(command, log).Dispose();
            ShowToast("Winetricks is opening. Choose \"Select the default wineprefix\", then what to install. Press Refresh here when it's done.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowToast(ex.Message, error: true);
        }
    }

    [RelayCommand]
    private void RefreshRuntimeList() => RefreshRuntimes();

    /// <summary>A prefix Proton has not set up yet gets set up by it first (see ProtonTools.SetUpPrefix).</summary>
    private async Task SetUpPrefixAsync(string log)
    {
        if (UEManager.Core.Stores.ProtonTools.PrefixVersion(PrefixPath) is not null || RuntimeTool is not { } tool)
            return;
        BusyText = $"Setting up the Wine prefix with {tool.Name}… The first time takes a minute.";
        using var process = StartLogged(UEManager.Core.Stores.ProtonTools.SetUpPrefix(tool, PrefixPath, SteamLibrary.SteamRoots().FirstOrDefault()), log);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{tool.Name} could not set up the Wine prefix (code {process.ExitCode}). See {log}.");
    }

    /// <summary>Starts a command with its environment, its output going to a log; "$0" is the log, "$@" the command.</summary>
    private Process StartLogged(UEManager.Core.Stores.ProtonLaunch launch, string log)
    {
        Directory.CreateDirectory(paths.LogsDir);
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = Directory.Exists(launch.WorkingDirectory) ? launch.WorkingDirectory : paths.Root };
        foreach (var part in new[] { "-c", "exec \"$@\" >>\"$0\" 2>&1", log, launch.FileName }.Concat(launch.Arguments))
            start.ArgumentList.Add(part);
        foreach (var (name, value) in launch.Environment)
            start.Environment[name] = value;
        Log.Info($"Running {launch.FileName} {string.Join(' ', launch.Arguments)} ({string.Join(", ", launch.Environment.Select(e => $"{e.Key}={e.Value}"))}); output in '{log}'.");
        return Process.Start(start) ?? throw new InvalidOperationException($"{launch.FileName} could not be started.");
    }

    // ── Game state: the loading line while the game starts, then "running" ──────

    public enum GameRunState
    {
        Idle,
        Starting,
        Running,
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGameStarting), nameof(IsGameRunning), nameof(IsGameIdle), nameof(LaunchButtonText), nameof(GameStatusText), nameof(CanLaunchWithProton), nameof(CanLaunch))]
    private GameRunState gameState;

    public bool CanLaunch => Game is not null && GameState == GameRunState.Idle;

    public bool IsGameStarting => GameState == GameRunState.Starting;
    public bool IsGameRunning => GameState == GameRunState.Running;
    public bool IsGameIdle => GameState == GameRunState.Idle;

    public string LaunchButtonText => GameState switch
    {
        GameRunState.Starting => "Starting…",
        GameRunState.Running => "Game running",
        _ => "Launch game",
    };

    [ObservableProperty]
    private string startingText = "";

    /// <summary>How long the watcher waits for the game's own process before it gives up on a start.</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(4);

    private Process? starter;
    private string? starterLog;
    private DateTime startedAt;
    private CancellationTokenSource? watcher;

    /// <summary>A start was asked for: the loading line shows until the game's own process is up.</summary>
    private void BeginStarting(Process? process, string? log)
    {
        starter = process;
        starterLog = log;
        startedAt = DateTime.Now;
        GameState = GameRunState.Starting;
        UpdateStartingText();
        WatchGame();
    }

    private void UpdateStartingText()
    {
        var seconds = (int)(DateTime.Now - startedAt).TotalSeconds;
        var firstStart = !IsSteamInstall && !Directory.Exists(Path.Combine(PrefixPath, "pfx"));
        StartingText = $"Starting Phantom Blade Zero… {seconds}s"
            + (seconds >= 15 && firstStart ? "  ·  the first start sets up the Wine prefix" : "")
            + (seconds >= 15 && !firstStart ? "  ·  loading" : "");
    }

    /// <summary>
    /// Watches the game for as long as a game folder is chosen: a start from this app or from elsewhere (Steam, a
    /// shortcut) shows as starting while only a launcher runs, then as running once the game's own process is up.
    /// </summary>
    private void WatchGame()
    {
        if (watcher is { IsCancellationRequested: false })
            return;
        var stop = watcher = new CancellationTokenSource();
        _ = Loop();

        async Task Loop()
        {
            while (!stop.IsCancellationRequested && Game is { } game)
            {
                var (running, started) = await Task.Run(() =>
                {
                    var any = GameProcess.IsRunning(game);
                    return (any, any && GameProcess.HasStarted(game));
                });
                if (stop.IsCancellationRequested)
                    return;
                Next(running, started);
                await Task.Delay(GameState == GameRunState.Starting ? 1000 : 2500);
            }
        }
    }

    private void Next(bool running, bool started)
    {
        if (GameState == GameRunState.Starting)
        {
            UpdateStartingText();
            if (started)
            {
                GameState = GameRunState.Running;
                ShowToast("Phantom Blade Zero is running. Mods can't be changed until it closes.");
            }
            else if (starter is { HasExited: true, ExitCode: not 0 } failed && !running)
            {
                GameState = GameRunState.Idle;
                ShowToast($"The start failed (code {failed.ExitCode}). See {starterLog}.", error: true);
            }
            else if (DateTime.Now - startedAt > StartTimeout)
            {
                GameState = running ? GameRunState.Running : GameRunState.Idle;
                if (!running)
                    ShowToast("The game did not start within 4 minutes." + (starterLog is null ? "" : $" See {starterLog}."), error: true);
            }
            return;
        }
        // Started or closed elsewhere.
        var now = started ? GameRunState.Running : running ? GameRunState.Starting : GameRunState.Idle;
        if (now == GameRunState.Starting && GameState == GameRunState.Idle)
        {
            starter = null;
            starterLog = null;
            startedAt = DateTime.Now;
        }
        if (now != GameState)
        {
            GameState = now;
            if (now == GameRunState.Idle)
                RefreshMods();
        }
    }

    // ── About ────────────────────────────────────────────────────────────────────

    public string Credit => AppInfo.Credit;
    public string UpstreamUrl => AppInfo.UpstreamUrl;
    public string ModifiedNotice => AppInfo.Modified;
    public string DataFolder => paths.Root;
    public string NoticeText => AppInfo.ReadLegal("NOTICE.md");
    public string ContributorsText => AppInfo.ReadLegal("CONTRIBUTORS.md");
    public string LicenseText => AppInfo.ReadLegal("LICENSE");

    [RelayCommand]
    private void OpenUpstream() => host.Open(AppInfo.UpstreamUrl);

    // ── Updates of this app ──────────────────────────────────────────────────────

    private AppUpdate? latestUpdate;

    [ObservableProperty]
    private string updateStatus = "Not checked yet.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateButtonText), nameof(CanInstallUpdate), nameof(CanOpenReleases))]
    private bool updateAvailable;

    public bool CanInstallUpdate => UpdateAvailable && SelfUpdate.AppImagePath is not null;
    public bool CanOpenReleases => UpdateAvailable && SelfUpdate.AppImagePath is null;
    public string UpdateButtonText => latestUpdate is { } u ? $"Update to v{u.Version}" : "Update";

    [RelayCommand]
    private Task CheckForUpdate() => CheckForUpdateAsync(quiet: false);

    private async Task CheckForUpdateAsync(bool quiet)
    {
        try
        {
            if (!quiet)
                UpdateStatus = "Checking…";
            latestUpdate = await SelfUpdate.CheckAsync(http, AppInfo.Version);
            UpdateAvailable = latestUpdate is not null;
            OnPropertyChanged(nameof(UpdateButtonText));
            UpdateStatus = latestUpdate is { } u
                ? SelfUpdate.AppImagePath is null
                    ? $"Version {u.Version} is out. This copy is not an AppImage, so download it from the releases page."
                    : $"Version {u.Version} is out."
                : "You have the latest version.";
            if (quiet && latestUpdate is { } found)
                ShowToast($"Version {found.Version} is out. Open About to update.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Log.Warn($"The update check failed: {ex.Message}");
            UpdateStatus = quiet ? "Not checked yet." : $"Could not reach GitHub: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task InstallUpdate()
    {
        if (latestUpdate is not { } update || SelfUpdate.AppImagePath is not { } target)
            return;
        if (!await AskAsync($"Update to v{update.Version}?",
                $"This downloads {update.AssetName} from GitHub and replaces {target}. The new version starts the next time you open the app.",
                "Update"))
            return;
        if (await RunAsync("Downloading the update…", async () =>
            {
                var progress = new Progress<double>(share => BusyText = $"Downloading the update… {share:P0}");
                await SelfUpdate.InstallAsync(http, update, target, progress);
            }))
        {
            UpdateAvailable = false;
            UpdateStatus = $"Updated to v{update.Version}. Close and open the app again to use it.";
            ShowToast(UpdateStatus);
        }
    }

    [RelayCommand]
    private void OpenReleases() => host.Open(latestUpdate?.PageUrl ?? AppInfo.ReleasesUrl);

    [RelayCommand]
    private void OpenDataFolder() => host.Open(paths.Root);

    [RelayCommand]
    private void OpenLogs()
    {
        Directory.CreateDirectory(paths.LogsDir);
        host.Open(paths.LogsDir);
    }

    [RelayCommand]
    private void OpenGameFolder()
    {
        if (Game is not null)
            host.Open(Game.RootPath);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    /// <summary>Runs a step with the busy overlay; a failure becomes an error toast. True when it went through.</summary>
    private async Task<bool> RunAsync(string text, Func<Task> action)
    {
        BusyText = text;
        IsBusy = true;
        try
        {
            await action();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(text, ex);
            ShowToast(ex is ModException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException
                ? ex.Message
                : $"Something went wrong: {ex.Message}", error: true);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> AskAsync(string title, string message, string confirm, bool danger = false)
    {
        var question = new ConfirmDialogViewModel(title, message, confirm, danger);
        Dialog = question;
        var yes = await question.Answer;
        Dialog = null;
        return yes;
    }

    private async void ShowToast(string text, bool error = false)
    {
        toastTimer?.Cancel();
        var timer = toastTimer = new CancellationTokenSource();
        Toast = text;
        ToastIsError = error;
        try
        {
            await Task.Delay(error ? 9000 : 5000, timer.Token);
            Toast = null;
        }
        catch (TaskCanceledException)
        {
        }
    }

    [RelayCommand]
    private void DismissToast() => Toast = null;

    private void SaveSettings()
    {
        try
        {
            settings.Save(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The settings could not be saved: {ex.Message}");
        }
    }
}
