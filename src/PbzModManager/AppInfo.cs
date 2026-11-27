using System.Reflection;

namespace PbzModManager;

/// <summary>The app's name, version and the legal lines NOTICE.md asks every work based on UE MM to show.</summary>
internal static class AppInfo
{
    public const string Name = "Linux PBZ Mod Manager";

    /// <summary>The data folder name below ~/.local/share.</summary>
    public const string DataFolderName = "linux-pbz-mod-manager";

    public const string GameId = "phantom-blade-zero";

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>NOTICE.md term 1 (GPL section 7b): this exact line with the upstream address.</summary>
    public const string Credit = "Based on UE MM by KintaroModding and contributors";

    public const string UpstreamUrl = "https://github.com/KintaroModding/uemodmanager";

    /// <summary>NOTICE.md term 2 (GPL section 7c): a modified version says so.</summary>
    public const string Modified =
        "This is a modified version of UE MM: a Linux port with a new Avalonia interface. It is not the original and not an official release.";

    public static string ReadLegal(string fileName)
    {
        using var stream = typeof(AppInfo).Assembly.GetManifestResourceStream("Legal." + fileName);
        if (stream is null)
            return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
