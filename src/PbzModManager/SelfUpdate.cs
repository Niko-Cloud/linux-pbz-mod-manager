using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace PbzModManager;

/// <summary>A newer release of this port on GitHub, with the AppImage to download.</summary>
internal sealed record AppUpdate(string Version, string PageUrl, string AssetName, string AssetUrl, long Size, string? SumsUrl);

/// <summary>Looks for a newer release on GitHub and replaces the running AppImage with it.</summary>
internal static class SelfUpdate
{
    /// <summary>The AppImage this process runs from ($APPIMAGE, set by the AppImage runtime), or null when run another way.</summary>
    public static string? AppImagePath =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } path && File.Exists(path) ? path : null;

    /// <summary>The newest stable release when it is newer than <paramref name="current"/>, else null.</summary>
    public static async Task<AppUpdate?> CheckAsync(HttpClient http, string current, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{AppInfo.PortRepo}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancel);
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<GitHubRelease>(cancel)
            ?? throw new InvalidOperationException("GitHub sent an empty answer.");
        var version = release.Tag.TrimStart('v');
        if (!IsNewer(version, current))
            return null;
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
        var asset = release.Assets.FirstOrDefault(a => a.Name.EndsWith($"-{arch}.AppImage", StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Release {release.Tag} has no {arch} AppImage.");
        var sums = release.Assets.FirstOrDefault(a => a.Name == "SHA256SUMS");
        return new AppUpdate(version, release.Page, asset.Name, asset.Url, asset.Size, sums?.Url);
    }

    /// <summary>
    /// Downloads the AppImage next to the running one, checks it against SHA256SUMS and moves it over the running file.
    /// Linux keeps the old file alive for the running process, so the swap is safe; the new version starts on the next launch.
    /// </summary>
    public static async Task InstallAsync(HttpClient http, AppUpdate update, string target, IProgress<double>? progress = null,
        CancellationToken cancel = default)
    {
        if (update.SumsUrl is null)
            throw new InvalidOperationException("The release has no SHA256SUMS file, so the download cannot be checked.");
        var sums = await http.GetStringAsync(update.SumsUrl, cancel);
        var expected = sums.Split('\n')
            .Select(line => line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].Trim().TrimStart('*') == update.AssetName)
            .Select(parts => parts[0].Trim())
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"SHA256SUMS does not list {update.AssetName}.");

        var temp = target + ".update";
        try
        {
            using (var response = await http.GetAsync(update.AssetUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? update.Size;
                await using var input = await response.Content.ReadAsStreamAsync(cancel);
                await using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                    done += read;
                    if (total > 0)
                        progress?.Report((double)done / total);
                }
            }
            string actual;
            await using (var check = File.OpenRead(temp))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The download does not match its SHA-256 checksum, so it was thrown away.");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    /// <summary>Whether <paramref name="candidate"/> is a higher version than <paramref name="current"/> (1.2.3 or 1.2.3-beta.1; a pre-release sorts before its release).</summary>
    public static bool IsNewer(string candidate, string current)
    {
        var (a, aPre) = Split(candidate);
        var (b, bPre) = Split(current);
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y)
                return x > y;
        }
        if (aPre is null || bPre is null)
            return aPre is null && bPre is not null;
        return string.CompareOrdinal(aPre, bPre) > 0;
    }

    private static (int[] Numbers, string? Pre) Split(string version)
    {
        var text = version.TrimStart('v').Split('+')[0];
        var dash = text.IndexOf('-');
        var core = dash < 0 ? text : text[..dash];
        var numbers = core.Split('.').Select(part => int.TryParse(part, out var n) ? n : 0).ToArray();
        return (numbers, dash < 0 ? null : text[(dash + 1)..]);
    }

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string Tag,
        [property: JsonPropertyName("html_url")] string Page,
        [property: JsonPropertyName("assets")] List<GitHubAsset> Assets);

    private sealed record GitHubAsset(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("browser_download_url")] string Url,
        [property: JsonPropertyName("size")] long Size);
}
