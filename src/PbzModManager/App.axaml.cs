using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PbzModManager.ViewModels;
using PbzModManager.Views;
using UEManager.Core;
using UEManager.Core.Games;
using UEManager.Core.Mods;
using UEManager.Core.Storage;

namespace PbzModManager;

public sealed class App : Application
{
    private FileStream? dataLock;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            var error = Start(desktop.Args ?? [], window);
            if (error is not null)
                window.ShowStartError(error);
            desktop.Exit += (_, _) => dataLock?.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Sets up the data folder and the game; returns what stops the app, or null.</summary>
    private string? Start(string[] args, MainWindow window)
    {
        // --data-dir <folder> keeps a test run away from the real data folder.
        var index = Array.IndexOf(args, "--data-dir");
        var paths = index >= 0 && index + 1 < args.Length ? new AppPaths(args[index + 1]) : AppPaths.ForUser(AppInfo.DataFolderName);
        try
        {
            paths.EnsureWritable();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return $"{AppInfo.Name} cannot write to its data folder:\n{paths.Root}\n\n{ex.Message}";
        }
        Log.Initialize(paths.LogsDir);
        Log.Info($"Starting {AppInfo.Name} {AppInfo.Version}, data in '{paths.Root}'.");
        dataLock = DataFolderLock.TryTake(paths);
        if (dataLock is null)
            return $"{AppInfo.Name} is already running. Switch to its window.";
        ModManager.ClearStaging(paths);

        GameProfile profile;
        try
        {
            profile = GameProfile.BuiltIn().First(p => p.Id == AppInfo.GameId);
        }
        catch (Exception ex)
        {
            Log.Error("The game profile could not be read.", ex);
            return $"The Phantom Blade Zero profile could not be read: {ex.Message}";
        }
        var model = new MainViewModel(paths, AppSettings.Load(paths), window, profile);
        window.DataContext = model;
        window.Opened += async (_, _) => await model.StartAsync();
        return null;
    }
}
