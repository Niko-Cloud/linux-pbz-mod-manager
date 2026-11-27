using System.Runtime.InteropServices;
using Avalonia;

namespace PbzModManager;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // The file dialogs are the desktop's own, asked of the portal by PortalPicker (Avalonia's portal request names
            // an X11 parent, which crashes Nautilus under niri). Avalonia's dialog is only the fallback: GTK's when GTK
            // is installed, else its portal one.
            .With(new X11PlatformOptions { UseDBusFilePicker = !HasGtk() })
            .WithInterFont()
            .LogToTrace();

    private static bool HasGtk()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("PBZMM_USE_PORTAL") == "1")
            return false;
        if (!NativeLibrary.TryLoad("libgtk-3.so.0", out var handle))
            return false;
        NativeLibrary.Free(handle);
        return true;
    }
}
