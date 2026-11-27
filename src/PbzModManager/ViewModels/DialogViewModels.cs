using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UEManager.Core.Mods;

namespace PbzModManager.ViewModels;

/// <summary>A question in the window's overlay; the answer arrives through <see cref="Answer"/>.</summary>
public sealed partial class ConfirmDialogViewModel(string title, string message, string confirmText, bool danger) : ObservableObject
{
    private readonly TaskCompletionSource<bool> answer = new();

    public string Title { get; } = title;
    public string Message { get; } = message;
    public string ConfirmText { get; } = confirmText;
    public bool Danger { get; } = danger;

    public Task<bool> Answer => answer.Task;

    [RelayCommand]
    private void Confirm() => answer.TrySetResult(true);

    [RelayCommand]
    private void Cancel() => answer.TrySetResult(false);
}

/// <summary>One part of a download in the install review: a pak set, a UE4SS mod folder, a game file…</summary>
public sealed partial class PackageChoiceViewModel(PackageGroup package, bool selected, Action changed) : ObservableObject
{
    public PackageGroup Package { get; } = package;
    public string Name => Package.Name;
    public string TypeLabel => Package.TypeLabel;
    public string Detail => Package.Files.Count == 1 ? Package.RelativePaths[0] : $"{Package.Files.Count} files";

    [ObservableProperty]
    private bool isSelected = selected;

    partial void OnIsSelectedChanged(bool value) => changed();
}

/// <summary>What the player chose in the install review.</summary>
/// <param name="OwnFolder">The folder below ~mods for this mod's files, to keep it beside another; null puts them in ~mods.</param>
/// <param name="ShareFiles">Keep both, sharing the files that are byte for byte the same in both.</param>
public sealed record InstallChoice(IReadOnlyList<PackageGroup> Packages, string Name, string? Version, bool Replace, bool KeepSettings,
    string? OwnFolder, bool ShareFiles);

/// <summary>Where a download goes when an installed mod looks like it: as its update, or beside it (see UE MM's InstallPlaces).</summary>
public sealed partial class PlaceOptionViewModel(string label, bool keepsBoth, string? folder, bool shares, Action<PlaceOptionViewModel> changed)
    : ObservableObject
{
    public string Label { get; } = label;

    /// <summary>Installs the download as another mod, in a folder of its own in ~mods.</summary>
    public bool KeepsBoth { get; } = keepsBoth;

    /// <summary>The folder of the mod this updates, when it lives in one.</summary>
    public string? Folder { get; } = folder;

    public bool Shares { get; } = shares;

    [ObservableProperty]
    private bool isSelected;

    partial void OnIsSelectedChanged(bool value)
    {
        if (value)
            changed(this);
    }
}

/// <summary>
/// The review before an install: which parts of the download go in, under which name, where (as an update of an
/// installed mod, or beside it), and what the manager found (problems stop the install, warnings do not). Every change
/// is checked again. The choice of place follows UE MM's install review.
/// </summary>
public sealed partial class InstallReviewViewModel : ObservableObject
{
    private readonly ModManager manager;
    private readonly InstallPreview preview;
    private readonly TaskCompletionSource<InstallChoice?> answer = new();
    private InstallCheck? check;
    private string? placesKey;
    private bool placing;

    public InstallReviewViewModel(ModManager manager, InstallPreview preview)
    {
        this.manager = manager;
        this.preview = preview;
        var first = manager.FirstSelection(preview);
        foreach (var package in preview.Packages)
            Packages.Add(new PackageChoiceViewModel(package, first.Contains(package), Recheck));
        name = preview.SuggestedName;
        version = preview.SuggestedVersion ?? "";
        Recheck();
    }

    public string SourceName => preview.SourceFileName;

    public ObservableCollection<PackageChoiceViewModel> Packages { get; } = [];

    public ObservableCollection<PlaceOptionViewModel> Places { get; } = [];

    public bool HasPlaces => Places.Count > 1;

    [ObservableProperty]
    private string? placeNote;

    public ObservableCollection<string> Problems { get; } = [];

    public ObservableCollection<string> Warnings { get; } = [];

    public string? LeftOut => preview.LeftOutFiles.Count == 0 ? null
        : $"Not installed ({preview.LeftOutFiles.Count}): {string.Join(", ", preview.LeftOutFiles.Take(6))}{(preview.LeftOutFiles.Count > 6 ? "…" : "")}";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private string name;

    partial void OnNameChanged(string value)
    {
        // A kept mod's folder takes its name.
        if (SelectedPlace is { KeepsBoth: true })
            Recheck();
    }

    [ObservableProperty]
    private string version;

    [ObservableProperty]
    private bool keepSettings = true;

    [ObservableProperty]
    private string installText = "Install";

    [ObservableProperty]
    private bool hasEditedSettings;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool canInstall;

    public Task<InstallChoice?> Answer => answer.Task;

    private List<PackageGroup> Selected => Packages.Where(p => p.IsSelected).Select(p => p.Package).ToList();

    private string? SiteId => ModNaming.SiteModId(preview.SourceFileName);

    private PlaceOptionViewModel? SelectedPlace => Places.FirstOrDefault(p => p.IsSelected);

    private string? OwnFolder => SelectedPlace switch
    {
        null => null,
        { Shares: true } => null,
        { KeepsBoth: true } => manager.NewModFolder(string.IsNullOrWhiteSpace(Name) ? preview.SuggestedName : Name.Trim()),
        var place => place.Folder,
    };

    private bool ShareFiles => SelectedPlace is { Shares: true };

    private void Recheck()
    {
        Problems.Clear();
        Warnings.Clear();
        var selected = Selected;
        if (selected.Count == 0)
        {
            Problems.Add("Choose at least one part of the download.");
            check = null;
            CanInstall = false;
            return;
        }
        var plain = manager.Check(preview, selected, null);
        RefreshPlaces(selected, plain);
        var ownFolder = OwnFolder;
        check = ShareFiles ? manager.Check(preview, selected, null, shareFiles: true)
            : ownFolder is null ? plain
            : manager.Check(preview, selected, null, ownFolder);
        PlaceNote = SelectedPlace is { KeepsBoth: true } ? KeepBothNote(manager.PlacesFor(selected, null, SiteId)) : null;
        foreach (var problem in check.Problems)
            Problems.Add(problem.ToString());
        foreach (var warning in check.Warnings)
            Warnings.Add(warning.ToString());
        if (check.NeedsUe4ss)
            Warnings.Add("This mod needs UE4SS. Install it on the UE4SS page.");
        HasEditedSettings = check.HasEditedSettings;
        InstallText = check.Replaces is { } old ? $"Update \"{old.Name}\"" : "Install";
        CanInstall = check.CanInstall;
    }

    /// <summary>
    /// The places an installed mod that looks like this download offers: Update it, or Keep both (in a folder of its own
    /// in ~mods), or keep both and share the files that are the same. A download from the same mod page that shares no
    /// file (an optional file of the page, such as a voice pack) keeps both unless the player chooses Update.
    /// </summary>
    private void RefreshPlaces(IReadOnlyCollection<PackageGroup> selected, InstallCheck plain)
    {
        var places = manager.PlacesFor(selected, null, SiteId);
        var offer = plain.ShareOffer;
        var folderWorks = places.Any
            && manager.Check(preview, selected, null, manager.NewModFolder(preview.SuggestedName)) is { Replaces: null, Clashes: null or [] };
        var key = string.Join('|', places.Found.Select(f => $"{f.Mod.Id}:{f.CanUpdate}:{f.BySiteNumber}"))
            + $"|{folderWorks}|{plain.Replaces?.Id}|{offer?.Files}";
        if (key == placesKey)
            return;
        placesKey = key;
        placing = true;
        Places.Clear();
        var keep = folderWorks
            ? new PlaceOptionViewModel(places.SamePage ? "Keep both: install this as another mod"
                : "Keep both: install this as another mod, in a folder of its own in ~mods", true, null, false, OnPlaceChanged)
            : null;
        if (places.SamePage && keep is not null)
            Places.Add(keep);
        if (places.Any)
        {
            foreach (var mod in places.Updates)
            {
                var update = new PlaceOptionViewModel($"Update \"{mod.Mod.Name}\"", false, mod.Folder, false, OnPlaceChanged);
                Places.Add(update);
                if (mod == places.FirstUpdate)
                    update.IsSelected = true;
            }
        }
        else if (offer is not null && plain.Replaces is { } replaced)
        {
            var update = new PlaceOptionViewModel($"Update \"{replaced.Name}\"", false, null, false, OnPlaceChanged);
            Places.Add(update);
            update.IsSelected = true;
        }
        if (!places.SamePage && keep is not null)
            Places.Add(keep);
        if (offer is not null)
            Places.Add(new PlaceOptionViewModel($"Keep both, and share the {offer.Files} files that are the same in both", false, null, true, OnPlaceChanged));
        if (places.SamePage && keep is not null)
            keep.IsSelected = true;
        if (Places.Count > 0 && SelectedPlace is null)
            Places[0].IsSelected = true;
        placing = false;
        OnPropertyChanged(nameof(HasPlaces));
    }

    private static string KeepBothNote(InstallPlaces places)
    {
        var names = string.Join(", ", places.Found.Select(f => $"\"{f.Mod.Name}\""));
        return places.SamePage
            ? $"This download comes from the same mod page as {names}. A page can hold several files, such as optional ones: keep both for another file of the page, or choose Update for a newer version of the mod you have."
            : $"This mod and {names} may change the same things in the game. Then only one shows, even with both turned on: turn off the one you do not want.";
    }

    private void OnPlaceChanged(PlaceOptionViewModel place)
    {
        if (placing)
            return;
        placing = true;
        foreach (var other in Places.Where(p => p != place))
            other.IsSelected = false;
        placing = false;
        Recheck();
    }

    private bool CanRunInstall() => CanInstall && !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanRunInstall))]
    private void Install() => answer.TrySetResult(new InstallChoice(Selected, Name.Trim(),
        string.IsNullOrWhiteSpace(Version) ? null : Version.Trim(), check?.Replaces is not null, KeepSettings, OwnFolder, ShareFiles));

    [RelayCommand]
    private void Cancel() => answer.TrySetResult(null);
}

/// <summary>A Wine prefix the game can start in.</summary>
/// <param name="Version">The Proton that last set it up, from its version file; null when unknown or not made yet.</param>
public sealed record PrefixChoice(string Label, string Folder, string? Version)
{
    public string Detail => Version is null ? Folder : $"{Folder}  ·  set up by Proton {Version}";
}

/// <summary>A question with a line of text to type, such as a link.</summary>
public sealed partial class TextInputDialogViewModel(string title, string message, string initial, string confirmText) : ObservableObject
{
    private readonly TaskCompletionSource<string?> answer = new();

    public string Title { get; } = title;
    public string Message { get; } = message;
    public string ConfirmText { get; } = confirmText;

    [ObservableProperty]
    private string text = initial;

    public Task<string?> Answer => answer.Task;

    [RelayCommand]
    private void Confirm() => answer.TrySetResult(Text);

    [RelayCommand]
    private void Cancel() => answer.TrySetResult(null);
}
