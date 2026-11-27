namespace PbzModManager;

/// <summary>What the view models need from the window: file pickers, the clipboard and opening folders.</summary>
public interface IUiHost
{
    Task<string?> PickFileAsync(string title, IReadOnlyList<(string Name, string[] Patterns)> filters);

    Task<string?> PickFolderAsync(string title);

    Task CopyAsync(string text);

    void Open(string pathOrUrl);
}
