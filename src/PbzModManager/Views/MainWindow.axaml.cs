using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PbzModManager.ViewModels;
using UEManager.Core;

namespace PbzModManager.Views;

public partial class MainWindow : Window, IUiHost
{
    /// <summary>Below this width the mod list folds its type, size and date columns into a line under each name.</summary>
    public const double NarrowWidth = 1200;

    public MainWindow()
    {
        InitializeComponent();
        Classes.Set("narrow", Width < NarrowWidth);
        SizeChanged += (_, e) => Classes.Set("narrow", e.NewSize.Width < NarrowWidth);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    /// <summary>Replaces the window's content with a message when the app cannot start.</summary>
    public void ShowStartError(string message)
    {
        DataContext = null;
        Content = new Border
        {
            Classes = { "card" },
            Margin = new Avalonia.Thickness(40),
            MaxWidth = 560,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Cannot start", Classes = { "h2" } },
                    new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
    }

#pragma warning disable CS0618 // The 11.3 DataTransfer API is still settling; Data/DataFormats.Files work on X11 and Wayland.
    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.Data.Contains(DataFormats.Files) && DataContext is MainViewModel { HasGame: true } ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel { HasGame: true } model || e.Data.GetFiles() is not { } items)
            return;
        var files = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToList();
        if (files.Count > 0)
            await model.InstallDroppedAsync(files);
    }

#pragma warning restore CS0618

    public async Task<string?> PickFileAsync(string title, IReadOnlyList<(string Name, string[] Patterns)> filters)
    {
        // The desktop's own dialog first; the built-in one when the desktop has none.
        if (await PortalPicker.PickAsync(title, folder: false, filters) is { } picked)
            return picked.FirstOrDefault();
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"The file dialog failed ({StorageProvider.GetType().Name}): {ex.Message}");
            return null;
        }
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (await PortalPicker.PickAsync(title, folder: true, []) is { } picked)
            return picked.FirstOrDefault();
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"The folder dialog failed ({StorageProvider.GetType().Name}): {ex.Message}");
            return null;
        }
    }

    public async Task CopyAsync(string text)
    {
        if (Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    /// <summary>Opens a folder, file or address with the desktop's default program.</summary>
    public void Open(string pathOrUrl)
    {
        try
        {
            // ArgumentList, not one argument string: a path such as ".../Phantom Blade Zero" would be split at its spaces.
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(pathOrUrl);
            Process.Start(start);
        }
        catch (Exception ex)
        {
            Log.Warn($"'{pathOrUrl}' could not be opened: {ex.Message}");
        }
    }
}
