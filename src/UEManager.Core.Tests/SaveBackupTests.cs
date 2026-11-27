using System.IO.Compression;
using UEManager.Core.Games;
using UEManager.Core.Mods;
using UEManager.Core.Storage;

namespace UEManager.Core.Tests;

public class SaveBackupTests : IDisposable
{
    private readonly TestFolder folder = new();

    public void Dispose() => folder.Dispose();

    private string Saves => folder.Combine("Saves");

    private string Backups => folder.Combine("Backups");

    [Fact]
    public void Zips_the_save_folder()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        folder.File(@"Saves\Profiles\Profile.sav", "profile");

        var backup = SaveBackups.Create(Saves, Backups, new DateTime(2026, 10, 27, 21, 0, 0));

        Assert.Equal(Path.Combine(Backups, "saves 2026-10-27 21-00-00.zip"), backup);
        using var zip = ZipFile.OpenRead(backup);
        Assert.Equal(["Profiles/Profile.sav", "Slot1.sav"], zip.Entries.Select(e => e.FullName.Replace('\\', '/')).Order());
    }

    [Fact]
    public void Keeps_only_the_newest_six_by_default()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var start = new DateTime(2026, 10, 27, 21, 0, 0);
        var made = new List<string>();
        for (var i = 0; i < SaveBackups.DefaultKeep + 2; i++)
        {
            made.Add(SaveBackups.Create(Saves, Backups, start.AddMinutes(i)));
            File.SetLastWriteTimeUtc(made[^1], start.AddMinutes(i).ToUniversalTime());
        }

        var kept = SaveBackups.List(Backups);

        Assert.Equal(SaveBackups.DefaultKeep, kept.Count);
        Assert.Equal(made[^1], kept[0]);
        Assert.DoesNotContain(made[0], kept);
        Assert.DoesNotContain(made[1], kept);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    public void Keeps_the_chosen_number_and_removes_the_oldest(int keep)
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var start = new DateTime(2026, 10, 27, 21, 0, 0);
        var made = new List<string>();
        for (var i = 0; i < keep + 2; i++)
        {
            made.Add(SaveBackups.Create(Saves, Backups, start.AddMinutes(i), keep));
            File.SetLastWriteTimeUtc(made[^1], start.AddMinutes(i).ToUniversalTime());
        }

        Assert.Equal(made.Skip(2).Reverse(), SaveBackups.List(Backups));
        Assert.False(File.Exists(made[0]));
        Assert.False(File.Exists(made[1]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_invalid_retention_count_never_changes_saves_or_backups(int keep)
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var now = new DateTime(2026, 10, 27, 21, 0, 0);
        var backup = SaveBackups.Create(Saves, Backups, now);

        Assert.Throws<ArgumentOutOfRangeException>(() => SaveBackups.Create(Saves, Backups, now, keep));
        Assert.Throws<ArgumentOutOfRangeException>(() => SaveBackups.Restore(backup, Saves, Backups, now, keep));
        Assert.Equal([backup], SaveBackups.List(Backups));
        Assert.Equal("slot one", File.ReadAllText(Path.Combine(Saves, "Slot1.sav")));
    }

    [Fact]
    public void A_failed_backup_does_not_prune_even_after_lowering_the_count()
    {
        var save = folder.File(@"Saves\Slot1.sav", "slot one");
        var start = new DateTime(2026, 10, 27, 21, 0, 0);
        for (var i = 0; i < 8; i++)
            File.SetLastWriteTimeUtc(SaveBackups.Create(Saves, Backups, start.AddMinutes(i), 10), start.AddMinutes(i).ToUniversalTime());
        var before = SaveBackups.List(Backups);

        using (File.Open(save, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => SaveBackups.Create(Saves, Backups, start.AddHours(1), 1));

        Assert.Equal(before, SaveBackups.List(Backups));
        Assert.Empty(Directory.GetFiles(Backups, "*.tmp"));

        var newest = SaveBackups.Create(Saves, Backups, start.AddHours(2), 1);
        Assert.Equal([newest], SaveBackups.List(Backups));
    }

    [Fact]
    public void A_personal_backup_is_never_removed_by_the_count_and_does_not_count()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var start = new DateTime(2026, 10, 27, 21, 0, 0);
        var oldest = SaveBackups.Create(Saves, Backups, start, 10);
        File.SetLastWriteTimeUtc(oldest, start.ToUniversalTime());

        var kept = SaveBackups.SetPersonal(Backups, oldest, personal: true);
        for (var i = 1; i <= 4; i++)
            File.SetLastWriteTimeUtc(SaveBackups.Create(Saves, Backups, start.AddMinutes(i), 2), start.AddMinutes(i).ToUniversalTime());

        Assert.Equal(2, SaveBackups.List(Backups).Count);
        Assert.Equal([kept], SaveBackups.ListPersonal(Backups));
        Assert.Equal(start.ToUniversalTime(), File.GetLastWriteTimeUtc(kept));

        // Back among the normal ones, it is the oldest: the next backup removes it.
        var released = SaveBackups.SetPersonal(Backups, kept, personal: false);
        Assert.Empty(SaveBackups.ListPersonal(Backups));
        SaveBackups.Create(Saves, Backups, start.AddMinutes(10), 2);
        Assert.False(File.Exists(released));
    }

    [Fact]
    public void A_note_goes_with_its_backup_when_it_moves_and_when_it_is_deleted()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var start = new DateTime(2026, 10, 27, 21, 0, 0);
        var backup = SaveBackups.Create(Saves, Backups, start, 5, note: "  Before the final boss ");
        Assert.Equal("Before the final boss", SaveBackups.Notes(Backups)[SaveBackups.Key(Backups, backup)]);

        var kept = SaveBackups.SetPersonal(Backups, backup, personal: true);
        Assert.Equal("personal/" + Path.GetFileName(kept), SaveBackups.Key(Backups, kept));
        Assert.Equal("Before the final boss", SaveBackups.Notes(Backups)[SaveBackups.Key(Backups, kept)]);

        SaveBackups.SetNote(Backups, kept, "Clean start");
        Assert.Equal("Clean start", SaveBackups.Notes(Backups)[SaveBackups.Key(Backups, kept)]);

        SaveBackups.Delete(Backups, kept);
        Assert.False(File.Exists(kept));
        Assert.Empty(SaveBackups.Notes(Backups));
    }

    [Fact]
    public void The_count_removes_the_notes_of_the_backups_it_removes()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var start = new DateTime(2026, 10, 27, 21, 0, 0);
        var first = SaveBackups.Create(Saves, Backups, start, 2, note: "first");
        File.SetLastWriteTimeUtc(first, start.ToUniversalTime());
        for (var i = 1; i <= 2; i++)
            File.SetLastWriteTimeUtc(SaveBackups.Create(Saves, Backups, start.AddMinutes(i), 2), start.AddMinutes(i).ToUniversalTime());

        Assert.False(File.Exists(first));
        Assert.Empty(SaveBackups.Notes(Backups));
    }

    [Fact]
    public void A_broken_notes_file_loses_the_notes_but_never_a_backup()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        Directory.CreateDirectory(Backups);
        File.WriteAllText(Path.Combine(Backups, "notes.json"), "{ not json");

        var backup = SaveBackups.Create(Saves, Backups, new DateTime(2026, 10, 27, 21, 0, 0), 5, note: "fresh");

        Assert.True(File.Exists(backup));
        Assert.Equal("fresh", SaveBackups.Notes(Backups)[SaveBackups.Key(Backups, backup)]);
    }

    [Fact]
    public void Two_backups_in_one_second_both_stay()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var now = new DateTime(2026, 10, 27, 21, 0, 0);

        var first = SaveBackups.Create(Saves, Backups, now);
        var second = SaveBackups.Create(Saves, Backups, now);

        Assert.NotEqual(first, second);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public void A_restore_puts_back_exactly_the_backups_saves_and_backs_up_the_ones_of_now()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var backup = SaveBackups.Create(Saves, Backups, new DateTime(2026, 10, 27, 21, 0, 0));
        folder.File(@"Saves\Slot1.sav", "slot one, broken by a mod");
        folder.File(@"Saves\Slot2.sav", "slot two, made later");

        var before = SaveBackups.Restore(backup, Saves, Backups, new DateTime(2026, 10, 28, 9, 0, 0));

        Assert.Equal("slot one", File.ReadAllText(Path.Combine(Saves, "Slot1.sav")));
        Assert.False(File.Exists(Path.Combine(Saves, "Slot2.sav")));
        using (var zip = ZipFile.OpenRead(before!))
            Assert.Equal(["Slot1.sav", "Slot2.sav"], zip.Entries.Select(e => e.FullName).Order());
        Assert.Equal([Saves], Directory.GetDirectories(folder.Combine()).Where(d => d.StartsWith(Saves)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void The_oldest_backup_can_be_restored_with_the_chosen_retention_count(int keep)
    {
        folder.File(@"Saves\Slot1.sav", "oldest");
        var start = new DateTime(2026, 10, 27, 21, 0, 0);
        var oldest = SaveBackups.Create(Saves, Backups, start);
        File.SetLastWriteTimeUtc(oldest, start.ToUniversalTime());
        for (var i = 1; i < keep; i++)
        {
            folder.File(@"Saves\Slot1.sav", $"newer {i}");
            File.SetLastWriteTimeUtc(SaveBackups.Create(Saves, Backups, start.AddMinutes(i), keep), start.AddMinutes(i).ToUniversalTime());
        }

        var before = SaveBackups.Restore(oldest, Saves, Backups, start.AddHours(1), keep);

        Assert.Equal("oldest", File.ReadAllText(Path.Combine(Saves, "Slot1.sav")));
        Assert.Equal(keep, SaveBackups.List(Backups).Count);
        Assert.True(File.Exists(before));
        Assert.False(File.Exists(oldest));
    }

    [Fact]
    public void A_restore_without_saves_yet_makes_the_save_folder()
    {
        folder.File(@"Other\Slot1.sav", "slot one");
        var backup = SaveBackups.Create(folder.Combine("Other"), Backups, new DateTime(2026, 10, 27, 21, 0, 0));

        Assert.Null(SaveBackups.Restore(backup, Saves, Backups, new DateTime(2026, 10, 28, 9, 0, 0)));

        Assert.Equal("slot one", File.ReadAllText(Path.Combine(Saves, "Slot1.sav")));
    }

    [Fact]
    public void A_save_in_use_stops_the_restore_and_the_saves_stay()
    {
        folder.File(@"Saves\Slot1.sav", "slot one");
        var backup = SaveBackups.Create(Saves, Backups, new DateTime(2026, 10, 27, 21, 0, 0));
        folder.File(@"Saves\Slot1.sav", "slot one, now");

        using (File.Open(Path.Combine(Saves, "Slot1.sav"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<ModException>(() => SaveBackups.Restore(backup, Saves, Backups, new DateTime(2026, 10, 28, 9, 0, 0)));

        Assert.Equal("slot one, now", File.ReadAllText(Path.Combine(Saves, "Slot1.sav")));
        Assert.Equal([Saves], Directory.GetDirectories(folder.Combine()).Where(d => d.StartsWith(Saves)));
    }

    [Fact]
    public void A_missing_or_empty_save_folder_makes_no_backup()
    {
        Assert.False(SaveBackups.HasSaves(Saves));
        Assert.Throws<DirectoryNotFoundException>(() => SaveBackups.Create(Saves, Backups, DateTime.Now));
        Directory.CreateDirectory(Path.Combine(Saves, "Profiles"));
        Assert.False(SaveBackups.HasSaves(Saves));
        Assert.Throws<IOException>(() => SaveBackups.Create(Saves, Backups, DateTime.Now));
        Assert.Empty(SaveBackups.List(Backups));

        folder.File(@"Saves\Profiles\Profile.sav", "profile");
        Assert.True(SaveBackups.HasSaves(Saves));
    }

    [Fact]
    public void The_chosen_folder_wins_over_the_profile()
    {
        var profile = new GameProfile { Id = "g", DisplayName = "G", SaveFolder = @"%LOCALAPPDATA%\Game\Saved\SaveGames" };

        Assert.Equal(@"D:\Saves", SaveBackups.Folder(profile, null, @"D:\Saves", ProtonUser));
        Assert.Equal(Path.Combine(LocalAppData, "Game", "Saved", "SaveGames"),
            SaveBackups.Folder(profile, null, null, ProtonUser));
    }

    /// <summary>On Linux the game's %LOCALAPPDATA% is in its Proton prefix; a made-up one stands in for it.</summary>
    private static string? ProtonUser => OperatingSystem.IsWindows() ? null
        : Path.Combine(Path.GetTempPath(), "uemm-tests-prefix", "pfx", "drive_c", "users", "steamuser");

    private static string LocalAppData => OperatingSystem.IsWindows()
        ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        : Path.Combine(ProtonUser!, "AppData", "Local");

    [Fact]
    public void On_linux_a_save_folder_in_app_data_needs_the_proton_prefix()
    {
        if (OperatingSystem.IsWindows())
            return;
        var profile = new GameProfile { Id = "g", DisplayName = "G", SteamAppId = "999999999", SaveFolder = @"%APPDATA%\Game\Saves" };

        Assert.Equal(Path.Combine(ProtonUser!, "AppData", "Roaming", "Game", "Saves"), SaveBackups.Folder(profile, null, null, ProtonUser));
        // No prefix yet (the game never ran through Proton): unknown, not a folder of the Linux user.
        Assert.Null(SaveBackups.Folder(profile, null, null));
    }

    [Fact]
    public void Stellar_Blade_keeps_its_saves_in_local_app_data_in_a_folder_per_Steam_account()
    {
        var profile = GameProfile.BuiltIn().Single(p => p.Id == "stellar-blade");

        // Outside the install, the Steam ID's folder last: matched, or kept as * before a save.
        var saves = SaveBackups.Folder(profile, null, null, ProtonUser)!;
        Assert.Equal(Path.Combine(LocalAppData, "SB", "Saved", "SaveGames"),
            Path.GetDirectoryName(saves));
    }

    [Fact]
    public void WUCHANG_keeps_its_saves_in_local_app_data_in_a_folder_per_account()
    {
        var profile = GameProfile.BuiltIn().Single(p => p.Id == "wuchang-fallen-feathers");

        // Outside the install: known without the game. The account's folder is matched, or kept as * before a save.
        var saves = SaveBackups.Folder(profile, null, null, ProtonUser)!;
        Assert.StartsWith(Path.Combine(LocalAppData, "Project_Plague", "Saved") + Path.DirectorySeparatorChar, saves);
        Assert.Equal("GameSlots", Path.GetFileName(saves));
    }

    [Fact]
    public void A_star_in_the_save_folder_takes_the_folder_with_the_newest_save()
    {
        var pattern = Path.Combine(folder.Combine("Saved"), "*", "GameSlots");
        var profile = new GameProfile { Id = "g", DisplayName = "G", SaveFolder = pattern };

        // Before the first save: the path as written, which does not exist yet.
        Assert.Equal(pattern, SaveBackups.Folder(profile, null, null));

        // The game's other folders beside the account's do not match: they have no GameSlots.
        folder.File(@"Saved\Config\Game.ini", "settings");
        folder.File(@"Saved\111\GameSlots\Slot1.sav", "one");
        Assert.Equal(folder.Combine(@"Saved\111\GameSlots"), SaveBackups.Folder(profile, null, null));

        // A second account on the same PC: the one played last wins.
        folder.File(@"Saved\222\GameSlots\Slot1.sav", "two");
        File.SetLastWriteTimeUtc(folder.Combine(@"Saved\111\GameSlots\Slot1.sav"), DateTime.UtcNow.AddDays(-1));
        Assert.Equal(folder.Combine(@"Saved\222\GameSlots"), SaveBackups.Folder(profile, null, null));
        File.SetLastWriteTimeUtc(folder.Combine(@"Saved\111\GameSlots\Slot1.sav"), DateTime.UtcNow.AddDays(1));
        Assert.Equal(folder.Combine(@"Saved\111\GameSlots"), SaveBackups.Folder(profile, null, null));

        // The player's own choice still wins.
        Assert.Equal(@"D:\Saves", SaveBackups.Folder(profile, null, @"D:\Saves"));
    }

    [Fact]
    public void A_save_folder_in_the_install_folder_is_found_once_the_game_is()
    {
        var profile = new GameProfile { Id = "g", DisplayName = "G", ProjectFolder = "TestGame", SaveFolder = "{Project}/Saved/SaveGames" };
        var game = GameLocator.Resolve(profile, folder.Game(), GameStore.Manual)!;

        Assert.True(SaveBackups.IsAvailable(profile));
        Assert.Null(SaveBackups.Folder(profile, null, null));
        Assert.Equal(Path.Combine(game.RootPath, "TestGame", "Saved", "SaveGames"), SaveBackups.Folder(profile, game, null));
        Assert.Equal(@"D:\Saves", SaveBackups.Folder(profile, game, @"D:\Saves"));
    }

    [Fact]
    public void Without_a_known_save_folder_there_are_no_save_backups()
    {
        var profile = new GameProfile { Id = "g", DisplayName = "G" };

        Assert.False(SaveBackups.IsAvailable(profile));
        Assert.Null(SaveBackups.Folder(profile, null, null));
        Assert.Null(SaveBackups.Folder(profile, null, @"D:\Saves"));
        Assert.False(new AppSettings().BackUpSavesOnLaunch);
    }

    [Fact]
    public void Hides_the_user_name_in_shared_text()
    {
        var text = Privacy.HideUser(@"Game at C:\Users\Kintaro\Games\X; log D:\Backup\kintaro\a.txt; word Kintaro stays",
            @"C:\Users\Kintaro", "Kintaro");

        Assert.Equal(@"Game at %USERPROFILE%\Games\X; log D:\Backup\<user>\a.txt; word Kintaro stays", text);
    }
}
