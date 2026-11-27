# Linux PBZ Mod Manager

A mod manager for **Phantom Blade Zero** on **Linux** (Steam + Proton), with a native Avalonia interface in UE MM's
look: the ink, rice paper and cinnabar palette, the sidebar with the game's emblem, and the cover art.

> Based on UE MM by KintaroModding and contributors: https://github.com/KintaroModding/uemodmanager
>
> This is a **modified version** of UE MM: a Linux port with a new interface. It is not the original and not an
> official release. Please report problems with this port here, not to the UE MM project.

![Mods page](docs/screenshot-mods.png)

## What it does

- **Finds the game** in every Steam library: native Steam (`~/.local/share/Steam`, `~/.steam/steam`), Flatpak and
  Snap, including extra libraries on other drives. If Steam or the game is not found, the Home page asks for the
  game folder (type it or browse to it). The folder is remembered.
- **Installs mods** from zip / 7z / rar downloads, unpacked folders, or loose `.pak/.utoc/.ucas` files. You can also
  drag them onto the window. An install review shows what goes where, plus any problems or clashes, before anything
  is copied.
- **One box per mod page** on the Mods page: every mod has a header with its Nexus number, name, file count and a
  link to its page; mods with the same number (from the download's name) share a box, with MAIN / OPTIONAL on each
  file (an optional file installed with Keep both sits in a folder of its own in `~mods`). A mod whose download has
  no number gets "Add mod page…" to paste its link. Boxes fold up (each, or all at once) and stay folded.
- **Tracks every file** it places (with SHA-256). Turn mods on and off, update them, uninstall them, or use
  *Test without mods*. Files it did not place are never touched.
- **UE4SS**: one-click download and install of the build made for Phantom Blade Zero, or install one from a file.
  You can also update it, remove it, or open its log.
- **Proton launch option**: UE4SS loads through `dwmapi.dll`, and Wine ignores that DLL unless Steam starts the game
  with
  ```
  WINEDLLOVERRIDES="dwmapi=n,b" %command%
  ```
  The **Proton** tab sets this for each Steam account on the computer. It keeps your other options (`gamemoderun`,
  `PROTON_*` variables, game arguments, other DLL overrides). Steam must be closed while the setting is written
  (the app offers to close it), and the old `localconfig.vdf` is kept as `localconfig.vdf.uemm-backup`.
- **Launch game** goes through Steam (`steam://rungameid/4115450`) for a Steam install, so Proton and your launch
  options apply.
- **Start through a Steam shortcut** ("Add a Non-Steam Game"): the manager finds the shortcut for the game folder and
  asks Steam to start it, exactly as its Play button does. It shows the shortcut's launch options and can add or remove
  UE4SS's override in them (Steam closed, `shortcuts.vdf` rewritten only when it round-trips byte for byte, with a
  backup). For Phantom Blade Zero this is the recommended way: started outside the Steam client, the main menu's 3D
  scene stays black.
- **Launch with Proton** for a copy outside your Steam libraries: pick the exe and any Proton on the machine (Valve's
  from your Steam libraries, GE-Proton and other builds in `compatibilitytools.d`). The game gets its own Wine prefix
  in the data folder, UE4SS's DLL override is set for you, and it starts through `umu-run` when that is installed
  (or the `proton` script directly). The game's output goes to `logs/proton-*.log`.
  Launch options are written as in Steam: `NAME=value` variables, wrappers such as `mangohud` or `gamemoderun`,
  `%command%`, then the game's own arguments; a `WINEDLLOVERRIDES` of yours is merged with UE4SS's.
  The prefix can also be a Steam shortcut's (found in `shortcuts.vdf` and `compatdata`), so starting from Steam and
  from the manager share one prefix; a prefix set up by another Proton build is pointed out.
- **Prefix runtimes**: one-click installs of Visual C++ 2015–2022 (`vcrun2022`) and `d3dcompiler_47` into the
  chosen prefix with the chosen Proton (winetricks with that Proton's own Wine), with Installed ✓ read from the prefix's
  `winetricks.log`; "Open winetricks…" for anything else. Refused while the game runs.
- **While the game starts** a loading line runs across the top and under the Launch button, until the game's own
  process is up; then the app shows "Game running" (also for a start from Steam). Launch refuses a second start, and
  mods can't be changed while the game runs.

## Build and run

You need the .NET SDK 8 or newer (`sudo pacman -S dotnet-sdk`, `sudo apt install dotnet-sdk-8.0`, …).

```bash
# run from source
dotnet run --project src/PbzModManager

# self-contained release in dist/ (runs without .NET installed)
./build.sh

# …and install it for your user: ~/.local/bin, app menu entry and icon
./build.sh install
```

`./build.sh appimage` also packs `dist/Linux_PBZ_Mod_Manager-<version>-x86_64.AppImage` (needs
[appimagetool](https://github.com/AppImage/appimagetool); `APPIMAGETOOL=/path/to/it` if it is not on your PATH).

The app keeps its data (mod library, backups, logs, settings) in `~/.local/share/linux-pbz-mod-manager`.
`--data-dir <folder>` uses another folder.

## Layout

| Folder | What |
|---|---|
| `src/PbzModManager` | The Avalonia app (new in this port). Its theme ports UE MM's `Palette.xaml`/`Controls.xaml`; the PBZ emblem and cover art are UE MM's `Theme/Art/phantom-blade-zero` |
| `src/UEManager.Core` | UE MM's mod engine, with Linux support added (Steam discovery, Proton process detection, Steam launch through `xdg-open`, launch-option editing, save folders in the Proton prefix, Windows-safe folder names) |
| `src/UEManager.Cli` | UE MM's command-line tool (unchanged, portable) |
| `src/*.Tests` | xUnit tests |

UE MM's Windows interface (WPF) was removed. It is still in the git history and in the upstream repository.

## Tests

```bash
cd src && DOTNET_ROLL_FORWARD=Major dotnet test
```

All tests pass on Linux (848 Core, 42 CLI), none skipped. Tests of features only the Windows app has (its .exe self-update, starting the .exe with arguments, the Epic Games Launcher, Windows file-sharing holds) were removed. UE MM's tests were written with Windows paths and Windows
file locking; on Linux `TestPaths.Native` turns `C:\x\y` into `/x/y`, and `FileHold` makes a held file's folder
read-only, which is how a change is refused on Linux.

## Releases

GitHub Actions runs the tests on every push and pull request (`.github/workflows/ci.yml`). Pushing a version tag
builds and publishes a release with the AppImage, a `.tar.gz` and `SHA256SUMS` (`.github/workflows/release.yml`):

```bash
git tag v0.1.0
git push origin v0.1.0
```

A tag with a suffix, such as `v0.2.0-beta.1`, is published as a pre-release.

## License

GNU GPL v3 with the additional terms in [NOTICE.md](NOTICE.md) (credit line, marking as modified, names).
Contributors to UE MM: [CONTRIBUTORS.md](CONTRIBUTORS.md). The original README is kept in
[docs/UPSTREAM-README.md](docs/UPSTREAM-README.md).
