using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using UEManager.Core.Mods;

namespace PbzModManager.ViewModels;

/// <summary>A mod in the list. Turning the switch enables or disables it in the game right away.</summary>
public sealed partial class ModItemViewModel : ObservableObject
{
    private readonly Func<ModItemViewModel, bool, Task> setEnabled;
    private bool loading;

    public ModItemViewModel(ModRecord record, Func<ModItemViewModel, bool, Task> setEnabled)
    {
        Record = record;
        this.setEnabled = setEnabled;
        loading = true;
        IsEnabled = record.Enabled;
        loading = false;
        Integrity = ModManager.Integrity(record);
    }

    public ModRecord Record { get; }
    public string Id => Record.Id;
    public string Name => Record.Name;
    public string Version => Record.Version is { Length: > 0 } v ? "v" + v : "";
    public string TypeLabel => Record.TypeLabel;
    public string Size => FormatSize(Record.TotalSize);
    public string Installed => Record.InstalledAt.LocalDateTime.ToString("yyyy-MM-dd");
    public bool NeedsUe4ss => Record.NeedsUe4ss;

    /// <summary>Type, size and date in one line, for a narrow window.</summary>
    public string MetaLine => $"{TypeLabel}  ·  {Size}  ·  {Installed}";
    public ModIntegrity Integrity { get; }

    public string? Problem => Integrity switch
    {
        ModIntegrity.FilesMissing => "Files missing",
        ModIntegrity.FilesChanged => "Files changed",
        _ => null,
    };

    public bool HasProblem => Problem is not null;

    /// <summary>
    /// The mod's number on the mod site: from its download's name, else from the page link the player added; null when
    /// neither tells it.
    /// </summary>
    public string? SiteId => UEManager.Core.Mods.ModNaming.SiteModId(Record.SourceFileName) ?? NexusNumber(Record.CatalogPage);

    /// <summary>The mod number in a Nexus Mods link, such as …/phantombladezero/mods/444?tab=files.</summary>
    internal static string? NexusNumber(string? url) =>
        url is not null && System.Text.RegularExpressions.Regex.Match(url, @"nexusmods\.com/[^/]+/mods/(\d+)") is { Success: true } m
            ? m.Groups[1].Value
            : null;

    /// <summary>Installed with Keep both: its ~mods files are in a folder of their own.</summary>
    public bool InOwnFolder => Record.Files.Any(f => f.Target == DeployTarget.Mods && f.FileName.Contains('/'));

    /// <summary>In a box of mods from one mod page: the page's main file, or one of its optional files.</summary>
    [ObservableProperty]
    private string? roleLabel;

    public bool IsOptional => RoleLabel == "OPTIONAL";

    partial void OnRoleLabelChanged(string? value) => OnPropertyChanged(nameof(IsOptional));

    [ObservableProperty]
    private bool isEnabled;

    /// <summary>Puts the switch back without changing the mod, after a change failed.</summary>
    public void Reset(bool enabled)
    {
        loading = true;
        IsEnabled = enabled;
        loading = false;
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (!loading)
            _ = setEnabled(this, value);
    }

    public bool Matches(string filter) =>
        filter.Length == 0
        || Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || TypeLabel.Contains(filter, StringComparison.OrdinalIgnoreCase);

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B",
    };
}

/// <summary>A Steam account's launch options for the game, with the Proton fix applied or not.</summary>
public sealed partial class ProtonAccountViewModel(UEManager.Core.Stores.SteamAccountOptions account, string dll) : ObservableObject
{
    public UEManager.Core.Stores.SteamAccountOptions Account { get; } = account;
    public string Title => Account.PersonaName is { Length: > 0 } persona ? $"{persona}  ·  {Account.AccountId}" : $"Steam account {Account.AccountId}";
    public string Options => Account.LaunchOptions.Length == 0 ? "(none)" : Account.LaunchOptions;
    public bool IsFixed => UEManager.Core.Stores.SteamLaunchOptions.HasOverride(Account.LaunchOptions, dll);
    public string Status => IsFixed ? "Ready for UE4SS" : "Needs the launch option";
    public string Preview => UEManager.Core.Stores.SteamLaunchOptions.WithOverride(Account.LaunchOptions, dll);
}

/// <summary>
/// A box of the Mods page: the mods of one mod page (the same number on the mod site), a main file and its optional
/// files such as a voice pack, or a mod alone. The box folds up to its header.
/// </summary>
public sealed partial class ModGroupViewModel : ObservableObject
{
    private readonly Action<ModGroupViewModel>? expandedChanged;

    public ModGroupViewModel(string key, string? siteId, IReadOnlyList<ModItemViewModel> items, string? pageUrl, bool expanded,
        Action<ModGroupViewModel>? expandedChanged)
    {
        Key = key;
        SiteId = siteId;
        PageUrl = pageUrl;
        // The main file: one not kept beside the others in a folder of its own, else the first installed.
        var ordered = items
            .OrderBy(m => m.InOwnFolder ? 1 : 0)
            .ThenBy(m => m.Record.InstalledAt)
            .ToList();
        Items = ordered;
        foreach (var item in ordered)
            item.RoleLabel = IsGroup ? (item == ordered[0] ? "MAIN" : "OPTIONAL") : null;
        isExpanded = expanded;
        this.expandedChanged = expandedChanged;
    }

    /// <summary>What the box is remembered by: the mod number, else the mod's id.</summary>
    public string Key { get; }

    public string? SiteId { get; }

    public IReadOnlyList<ModItemViewModel> Items { get; }

    public bool IsGroup => Items.Count > 1;

    public string Title => Items[0].Name;

    public string PageBadge => SiteId is null ? "NO MOD PAGE" : $"NEXUS #{SiteId}";

    public bool HasSiteId => SiteId is not null;

    public string Summary => Items.Count switch
    {
        1 => "1 file",
        2 => "2 files  ·  +1 optional",
        var n => $"{n} files  ·  +{n - 1} optional",
    };

    public string? PageUrl { get; }

    public bool HasPage => PageUrl is not null;

    public bool CanAddPage => PageUrl is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chevron))]
    private bool isExpanded;

    /// <summary>▾ open, ▸ folded: a path, drawn like the other icons.</summary>
    public string Chevron => IsExpanded ? "M 4,6 L 8,10 L 12,6" : "M 6,4 L 10,8 L 6,12";

    partial void OnIsExpandedChanged(bool value) => expandedChanged?.Invoke(this);

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

/// <summary>A runtime the game's prefix can get from winetricks, such as Visual C++.</summary>
public sealed partial class RuntimeItemViewModel(string component, string label, string description) : ObservableObject
{
    public string Component { get; } = component;
    public string Label { get; } = label;
    public string Description { get; } = description;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMissing))]
    private bool isInstalled;

    public bool IsMissing => !IsInstalled;
}
