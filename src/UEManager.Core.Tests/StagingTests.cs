using System.IO.Compression;
using UEManager.Core.Mods;

namespace UEManager.Core.Tests;

public class StagingTests
{
    private static string Zip(TestFolder folder, string name, params string[] entries)
    {
        var path = folder.Combine(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write("content of " + entry);
        }
        return path;
    }

    [Fact]
    public void Extracts_a_zip_and_finds_packages()
    {
        using var folder = new TestFolder();
        var zip = Zip(folder, "mod.zip", "Mod/Sharp_P.pak", "Mod/Sharp_P.utoc", "Mod/Sharp_P.ucas", "readme.txt");
        var staging = folder.Combine("staging");

        ArchiveStager.Stage(zip, staging);
        var scan = PackageScanner.Scan(staging);

        var package = Assert.Single(scan.Packages);
        Assert.Equal("Sharp_P", package.Name);
        Assert.Equal("", package.Folder);
        Assert.Equal(PackageKind.IoStore, package.Kind);
        Assert.Empty(package.Problems);
        Assert.Equal(1, scan.IgnoredFileCount);
    }

    [Fact]
    public void A_folder_that_holds_the_staging_folder_is_refused()
    {
        using var folder = new TestFolder();
        folder.File(@"App\Mod\Sharp_P.pak", "pak");
        var staging = folder.Combine("App", "Data", "staging", "1");

        var error = Assert.Throws<ModException>(() => ArchiveStager.Stage(folder.Combine("App"), staging));

        Assert.Contains("Data folder", error.Message);
        Assert.False(Directory.Exists(staging));

        // A staging folder below a folder whose name only starts the same is not inside.
        folder.File(@"Mod\Sharp_P.pak", "pak");
        ArchiveStager.Stage(folder.Combine("Mod"), folder.Combine("Mod2", "staging"));
        Assert.True(File.Exists(folder.Combine("Mod2", "staging", "Mod", "Sharp_P.pak")));
    }

    [Theory]
    [InlineData("../evil.pak")]
    [InlineData("Mod/../../evil.pak")]
    [InlineData("C:/evil.pak")]
    public void Refuses_entries_that_leave_the_staging_folder(string entry)
    {
        using var folder = new TestFolder();
        var zip = Zip(folder, "bad.zip", entry);

        var error = Assert.Throws<ModException>(() => ArchiveStager.Stage(zip, folder.Combine("staging")));
        Assert.Contains("unsafe path", error.Message);
        Assert.False(File.Exists(folder.Combine("evil.pak")));
    }

    [Fact]
    public void A_loose_package_file_brings_its_companions()
    {
        using var folder = new TestFolder();
        var pak = folder.File(@"Downloads\Sharp_P.pak");
        folder.File(@"Downloads\Sharp_P.utoc");
        folder.File(@"Downloads\Sharp_P.ucas");
        folder.File(@"Downloads\Other_P.pak");
        var staging = folder.Combine("staging");

        ArchiveStager.Stage(pak, staging);

        Assert.Equal(["Sharp_P.pak", "Sharp_P.ucas", "Sharp_P.utoc"],
            Directory.GetFiles(staging).Select(f => Path.GetFileName(f)).Order().ToArray());
    }

    [Fact]
    public void An_incomplete_iostore_pair_is_a_problem()
    {
        using var folder = new TestFolder();
        folder.File(@"staging\Broken_P.utoc");

        var package = Assert.Single(PackageScanner.Scan(folder.Combine("staging")).Packages);

        Assert.NotEmpty(package.Problems);
    }

    [Fact]
    public void Variant_folders_become_separate_packages()
    {
        using var folder = new TestFolder();
        folder.File(@"staging\Download\Options\Red\Blade_P.pak");
        folder.File(@"staging\Download\Options\Blue\Blade_P.pak");

        var scan = PackageScanner.Scan(folder.Combine("staging"));

        Assert.Equal(["Blue/Blade_P", "Red/Blade_P"], scan.Packages.Select(p => p.Label).ToArray());
    }

    [Fact]
    public void Folders_at_the_top_of_a_zip_keep_their_full_names()
    {
        using var folder = new TestFolder();
        var zip = Zip(folder, "options.zip", "x1.5/More_P.pak", "x2/More_P.pak");
        var staging = folder.Combine("staging");

        ArchiveStager.Stage(zip, staging);

        Assert.Equal(["x1.5/More_P", "x2/More_P"], PackageScanner.Scan(staging).Packages.Select(p => p.Label));
    }

    [Fact]
    public void Natural_order_compares_numbers_by_value()
    {
        string[] names = ["x10", "x2", "x1.5", "X3", "b", "a"];

        Assert.Equal(["a", "b", "x1.5", "x2", "X3", "x10"], names.Order(NaturalOrder.Instance));
    }

    [Fact]
    public void A_settings_file_in_the_mods_folder_goes_with_the_mod_of_that_name()
    {
        using var folder = new TestFolder();
        folder.File(@"staging\ProjectPBZ\PBZModLoader\mods\PVLW_SpeakerHighlight\main.js", "the mod");
        folder.File(@"staging\ProjectPBZ\Content\Paks\~mods\SpeakerHighlight.json", @"{""color"":""#FFE9A8""}");

        var scan = PackageScanner.Scan(folder.Combine("staging"), projectFolder: "ProjectPBZ", exeFolder: "platform/steam");

        var package = Assert.Single(scan.Packages);
        Assert.Equal(PackageScanner.ForModLoader, package.NeedsLoader);
        Assert.Contains("ProjectPBZ/Content/Paks/~mods/SpeakerHighlight.json", package.RelativePaths);
        Assert.Contains(package.Files, f => f.EndsWith("SpeakerHighlight.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(scan.IgnoredFiles, f => f.EndsWith("SpeakerHighlight.json", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_settings_file_in_the_mods_folder_without_a_mod_of_that_name_goes_to_the_mods_folder()
    {
        using var folder = new TestFolder();
        folder.File(@"staging\ProjectPBZ\Content\Paks\~mods\SpeakerHighlight.json", "{}");

        var scan = PackageScanner.Scan(folder.Combine("staging"), projectFolder: "ProjectPBZ", exeFolder: "platform/steam");

        var package = Assert.Single(scan.Packages);
        Assert.Equal("SpeakerHighlight", package.Name);
        Assert.Equal(DeployTarget.InstallRoot, package.Target);
        Assert.Equal(["ProjectPBZ/Content/Paks/~mods/SpeakerHighlight.json"], package.RelativePaths);
        Assert.DoesNotContain(scan.IgnoredFiles, f => f.EndsWith("SpeakerHighlight.json", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_settings_file_in_the_mods_folder_is_found_below_the_downloads_own_folder()
    {
        using var folder = new TestFolder();
        folder.File(@"staging\PBZ-SpeakerHighlight-PVLW\ProjectPBZ\PBZModLoader\mods\PVLW_SpeakerHighlight\main.js", "the mod");
        folder.File(@"staging\PBZ-SpeakerHighlight-PVLW\ProjectPBZ\Content\Paks\~mods\SpeakerHighlight.json", "{}");

        var scan = PackageScanner.Scan(folder.Combine("staging"), projectFolder: "ProjectPBZ", exeFolder: "platform/steam");

        var package = Assert.Single(scan.Packages);
        Assert.Contains("ProjectPBZ/Content/Paks/~mods/SpeakerHighlight.json", package.RelativePaths);
        Assert.Empty(scan.LeftOutFiles);
    }

    [Fact]
    public void A_pak_of_that_name_stays_in_the_mods_folder_and_the_settings_file_is_a_part_of_its_own()
    {
        using var folder = new TestFolder();
        folder.File(@"staging\SpeakerHighlight_P.pak", "pak");
        folder.File(@"staging\ProjectPBZ\Content\Paks\~mods\SpeakerHighlight.json", "{}");

        var scan = PackageScanner.Scan(folder.Combine("staging"), projectFolder: "ProjectPBZ", exeFolder: "platform/steam");

        var pak = Assert.Single(scan.Packages, p => p.Target == DeployTarget.Mods);
        Assert.Equal(["SpeakerHighlight_P.pak"], pak.RelativePaths);
        var settings = Assert.Single(scan.Packages, p => p.Target == DeployTarget.InstallRoot);
        Assert.Equal(["ProjectPBZ/Content/Paks/~mods/SpeakerHighlight.json"], settings.RelativePaths);
    }

    [Fact]
    public void The_settings_file_goes_with_each_copy_of_a_two_loader_zip_and_the_order_stays()
    {
        using var folder = new TestFolder();
        folder.File(@"staging\ProjectPBZ\Content\JavaScript\PBZModsMenu\Mods\PVLW_SpeakerHighlight\main.js", "menu copy");
        folder.File(@"staging\ProjectPBZ\PBZModLoader\mods\PVLW_SpeakerHighlight\main.js", "loader copy");
        folder.File(@"staging\ProjectPBZ\Content\Paks\~mods\SpeakerHighlight.json", "{}");
        var scan = PackageScanner.Scan(folder.Combine("staging"), projectFolder: "ProjectPBZ", exeFolder: "platform/steam");

        Assert.Equal(2, scan.Packages.Count);
        Assert.All(scan.Packages, copy =>
        {
            Assert.True(copy.IsAlternate);
            Assert.Contains("ProjectPBZ/Content/Paks/~mods/SpeakerHighlight.json", copy.RelativePaths);
        });
        Assert.Equal([PackageScanner.ForModsMenu, PackageScanner.ForModLoader], scan.Packages.Select(p => p.Variant));
    }

    [Theory]
    [InlineData(@"C:\Downloads\Sharp Blades-12-1-2-1730000000.zip", "Sharp Blades", "1.2")]
    [InlineData(@"C:\Downloads\Sharp_Blades_P.pak", "Sharp Blades", null)]
    [InlineData(@"C:\Downloads\Plain.7z", "Plain", null)]
    [InlineData(@"C:\Downloads\KintaroCdoDashTest_0.2.zip", "KintaroCdoDashTest", "0.2")]
    [InlineData(@"C:\Downloads\Sharp Blades v1.3.0.zip", "Sharp Blades", "1.3.0")]
    [InlineData(@"C:\Downloads\Mod 2.zip", "Mod 2", null)]
    [InlineData(@"C:\Downloads\Travel Anywhere 61 1.0.1 2026-10-29T13-42Z LbtEo64mS.zip", "Travel Anywhere", "1.0.1")]
    [InlineData(@"C:\Downloads\PhantomTweaks 1.0.0 44 1.0.0 2026-10-29T09-10Z iFHyWBRqE.zip", "PhantomTweaks", "1.0.0")]
    [InlineData(@"C:\Downloads\PBZ SpeakerHighlight PVLW 0.1.0 27 1 2026-10-29T06-37Z 5qSwPXtlu.zip", "PBZ SpeakerHighlight PVLW", "1")]
    [InlineData(@"C:\Downloads\PBZTuner_V1.0.2_21_3_2026-10-29T12-51Z_HOPKBToED.zip", "PBZTuner", "3")]
    [InlineData(@"C:\Downloads\PBZMapMarkers 1.8.2 Fog Teleport 134 1.8.2 2026-11-05T07-30Z YQ3oJLMF9(1).zip", "PBZMapMarkers 1.8.2 Fog Teleport", "1.8.2")]
    [InlineData(@"C:\Downloads\Travel Anywhere 61 1.0.1 2026-10-29T13-42Z LbtEo64mS (2).zip", "Travel Anywhere", "1.0.1")]
    [InlineData(@"C:\Downloads\Sharp Blades-12-1-2-1730000000 (1).zip", "Sharp Blades", "1.2")]
    [InlineData(@"C:\Downloads\Outfit (2).zip", "Outfit (2)", null)]
    [InlineData(@"C:\Downloads\Sharp Blades v1.3.0 (1).zip", "Sharp Blades v1.3.0 (1)", null)]
    public void Names_come_from_the_download(string source, string name, string? version)
    {
        Assert.Equal((name, version), ModNaming.FromSource(TestPaths.Native(source)));
    }
}
