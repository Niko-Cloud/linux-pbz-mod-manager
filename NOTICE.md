# Copyright and additional terms

UE MM
Copyright (C) 2026 KintaroModding and the contributors listed in CONTRIBUTORS.md

This program is free software: you can redistribute it and/or modify it under
the terms of the GNU General Public License as published by the Free Software
Foundation, version 3 (see LICENSE), with the additional terms below.

This program is distributed in the hope that it will be useful, but WITHOUT ANY
WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
PARTICULAR PURPOSE. See the GNU General Public License for more details.

## Additional terms under section 7 of the GPL

These terms apply to this program and to every work based on it.

1. Credit (section 7b). Keep this file and CONTRIBUTORS.md with the source code.
   Where a work based on this program shows its legal notices, such as an About
   page, keep showing the line "Based on UE MM by KintaroModding and contributors"
   with the address https://github.com/KintaroModding/uemodmanager.

2. Marked as different (section 7c). A modified version must not claim to be the
   original or an official release. Give it a name of its own (see term 3), and
   state in its legal notices that it is a modified version.

3. Names (section 7e). The GPL grants no rights under trademark law to the names
   "UE MM" and "KintaroModding". You may use them only to state truthfully where
   your work comes from.

## Libraries

The program includes SharpCompress, CommunityToolkit.Mvvm and AvalonEdit under
the MIT license. Their license texts are in src/UEManager.UI/Licenses and on the app's
About page.

## Modified version: Linux PBZ Mod Manager

This copy is a modified version of UE MM, named Linux PBZ Mod Manager. It is not the original and not an official
release. Changes, starting 2026-11-27: Linux support in UEManager.Core (Steam library discovery for native, Flatpak and
Snap Steam; detection of the running game under Wine/Proton; game launch through Steam; editing of Steam's launch
options for Proton's DLL override; Steam shortcuts ("Add a Non-Steam Game") found, started and given the DLL override;
launching with a chosen Proton and Wine prefix; installing runtimes into a prefix with winetricks; save folders in the
Proton prefix); an Avalonia interface for Phantom Blade Zero
(src/PbzModManager) that ports UE MM's look, in place of the WPF interface, which was removed; tests made to run on
Linux.
