# Valorant Director 0.1.0-alpha.4

This is a public Windows x64 alpha release. It is a self-contained zip with a private .NET 10 runtime, Python, the **replay preparation tools**, the **map tools**, and a **built-in automatic updater** included.

### New in 0.1.0-alpha.4
- **3× faster replay reading:** Reading a full ~48 MB replay drops from ~2m 21s to ~47s (**Building player movement** is 4.3× faster at ~18s vs ~76s), thanks to 1 MiB chunked `zlib` decompression, single-pass SHA-256, an attempt-local compact event stream (skipping 1.9 GB of redundant remote character updates across downstream reducers), faster movement parsing, and async multi-threaded GZip encoding in the decoder.
- **2×–3× faster match asset preparation:**
  - **Skins:** ~3× faster (parallel worker pool + fast PNG/BC texture encoding).
  - **Abilities:** ~1.6× faster with live per-agent progress percentages (`Preparing the abilities, part X of Y`) and cleaner non-flat cubemap/HDRI filtering.
  - **Sounds:** ~1.8× faster (in-memory Wwise `.pck` scanning + parallel audio conversion).
  - Removed the confusing *"small pieces could not be read"* warning on normal ready status lines (diagnostics remain in **Copy details**).
- **Studio UX & actor editing overhaul:**
  - Custom dark title bar matching the launcher and Studio chrome, and cleaner **Render…** top-bar button without the stray dropdown arrow.
  - Fixed initial viewport zoom, fixed white center gizmo dot so free-moving actors works smoothly without snapping onto an axis, added **Opacity** keyframing alongside visibility, and improved actor pathing (**Path to view** / **Walk** / **Run**).
  - Death animations now preview properly even while playback is paused.
- **Map, audio & ability fixes:** Improved Corrode/map decal & surface normals, restored missing ability/audio bindings (including Hush/Clove and round-start buy-phase barriers), and kept existing `0.1.0-alpha.1`–`0.1.0-alpha.3` installs auto-updating seamlessly to **`v0.1.0-alpha.4`**.

Valorant Director opens a VALORANT replay as a 3D scene. You place a camera, set the light and render a picture or a clip. It is unfinished, and parts of it will break. Unread replays in your `Demos` folder stay **Not read yet** until you pick one and choose **Read replay** (or use **Read all**), so Director does not tie up your PC decoding old games before the match you want. While replays are read, Demos shows color-coded status dots, live percentages, time estimates, **Read next**, and **Pause/Resume queue**.

## Supported patches

The replay preparation tools are tested with these VALORANT patches:

- 12.08
- 12.10
- 12.11
- 13.00
- 13.01
- 13.08
- 13.09
- 13.11

Other patches — including patches newer than **13.11** — are tried automatically with the nearest known transform. If a replay passes every check it opens as **Not tested with this game version**; if the game's format changed it is rejected with the patch name until the decoder is updated. Not every older patch has been tested with a whole match.

## What you need

- Windows 10 or 11, 64-bit.
- A graphics card with OpenGL 4.6. Path tracing also needs bindless textures.
- 16 GB of memory. Preparing a map needs 15 GB of free disk space and can take hours.
- A replay from a supported patch (a `.vrf` file saved by VALORANT).
- VALORANT installed on the same PC, with the game closed, to prepare maps, agents, guns, skins, effects and sounds from it. Assets already prepared on the PC are reused.

No game files, maps, agents, sounds or replays are in the download. The replay and map tools make what they need from your own installation and replay on your PC.

## How to start

1. Download the release zip and its `.sha256` from the releases page, check the SHA-256, and unzip the whole folder to a place you can write to. For example use `C:\Valorant Director`.
2. Open `Valorant-Director.exe`. The .NET runtime is included, so nothing has to be installed or downloaded.
3. Windows may warn about an unknown publisher because the app is not signed. Choose **More info**, then **Run anyway**. If that button is missing, right-click the zip, choose **Properties**, tick **Unblock**, and unzip it again.
4. Look at **Setup** on the start screen. It shows whether replay preparation and the working folder are ready.
5. Choose your replay. Replays in VALORANT's `Demos` folder appear on the start screen as **Not read yet** with their saved date and file size. Select the match you want and press **Read replay** (or double-click it) to prepare it under `%LOCALAPPDATA%\VALORANT Movie Maker`, or use **Browse demo** to open and read a `.vrf` from another folder. Previously prepared matches restore immediately.
6. Demos says when the match is ready, or what prepared assets it still needs. Close VALORANT and choose **Prepare this match** to make the map, agents and guns, skins, abilities and sounds this PC lacks from your installation. You can choose your **Cache folder** right inside **Prepare this match** (or under **Setup → Working folder**) to store prepared assets on any drive — if you already prepared maps or replays, Director asks if you want to move them to the new folder automatically. Prepared maps, agents, skins, and abilities are saved once and reused across all future replays. You can also uncheck **Skins**, **Abilities**, or **Match sounds** (or click **Map only**) to open a match as soon as its map finishes, and add optional assets later. Clicking **Remove / delete…** lets you hide a demo from the Demos menu without touching its `.vrf` file, free Director's prepared cache, or move the `.vrf` file to the Recycle Bin.
7. Open a ready match, create a project and render.

## Updating

Valorant Director now includes a **built-in automatic updater**:

1. The start screen quietly checks GitHub Releases on startup and every 15 minutes (or immediately via **Setup > Check for updates**).
2. When a newer release (starting with `v0.1.0-alpha.2`, `v0.1.0-alpha.3`, etc.) is published, an **Update available** banner appears at the top of the launcher.
3. Click **Update now** — Director downloads the new zip, verifies its SHA-256 checksum, swaps the app files cleanly, and restarts automatically.

Your saved projects (`Documents\VALORANT Movie Maker`) and prepared matches, maps, agents, skins, abilities and sounds (in `%LOCALAPPDATA%\VALORANT Movie Maker` or your chosen cache folder) live outside the app folder and stay safe across updates.

*(Manual updates still work too: close Director, download and verify the zip, unblock it if SmartScreen asks, and unzip into a fresh folder.)*

## What was tested

- **Clean setup:** the release zip was unpacked into a new folder with spaces and non-English letters in an empty Windows user profile, marked as downloaded from the internet, and run with only Windows on `PATH`. The app started on the bundled .NET runtime, the bundled Python and replay decoder ran, Setup accepted the replay tools and map tools and found VALORANT on the PC (Map preparation was **Ready**), the first screens opened without a crash, the app folder stayed unchanged, and the file list matched every file's SHA-256 (32 checks passed).
- **Supported replay:** the clean-setup check was run with a VALORANT 13.11 replay in the test profile's Demos folder. The start screen listed the replay with its saved date, file size, SHA-256, and **Not read yet** status waiting for **Read replay** (without auto-decoding it on startup). Running the bundled replay decoder directly on the same 13.11 replay reported `++Ares-Core+release-13.11` with status `Supported`.
- **Content check:** `tools/release/check_release.py` accepted the unpacked files; no game files, replays, local paths, personal names, e-mail addresses or keys are included.
- **Source build:** the release was built from the tagged source on `main` with `tools/Build-Release.ps1` and the map tools made by `tools/Build-Exporters.ps1` and `tools/Build-MapTools.ps1`.
- **Limits of these checks:** the clean test cannot copy another Windows version, another graphics card, SmartScreen's own window, or a second PC. A full run from a fresh download to a rendered clip with maps and agents made on that same PC was not part of these checks.

## Known limitations

- Replays from patches newer than 13.11 are tried automatically with the nearest known transform (marked **Not tested with this game version** if compatible), and rejected if the game's format changed until the decoder is updated. Other older patches may work and are also marked as not tested.
- Deathmatch and matches with more than ten players cannot be prepared.
- Preparing maps, agents, guns, skins, effects and sounds needs VALORANT installed on the same PC, with the game closed. Preparing a map needs 15 GB of free disk space and can take hours.
- Sounds are partial: voices, the announcer, spike beeps, some kill sounds and sounds only some players hear are missing or approximate, and the mix is close to the game rather than identical.
- Many agent abilities are missing or simplified. Some skin glows, glass and ability objects are left out.
- How players move between recorded positions is partly inferred: run cycles, some reloads and some weapon states.
- Materials and light come close to the game but do not match it.
- Player names are not read; players are shown by agent.
- Moment effects are authored art; only their timing and positions come from the replay.
- H.265, ProRes and videos on in-world screens need your own `ffmpeg.exe` (Setup > Locate ffmpeg). MP4 (H.264), PNG and EXR do not need it.
- **Play yourself** needs `val-sim`, a separate program that is not out yet.

## If something goes wrong

Open a bug report on GitHub with your app version, graphics card, VALORANT patch and the details from **Setup > Copy details**. The issue form says where to find each of them. Please do not attach replays, because they contain data about everyone in the match.

## Licence

MIT License. The source of this version is tag `v0.1.0-alpha.4` at https://github.com/Junjie222/val-director. Licences of the parts by others are in `THIRD_PARTY_NOTICES.md`.

Valorant Director was created under Riot Games' "Legal Jibber Jabber" policy using assets owned by Riot Games. Riot Games does not endorse or sponsor this project. It is an independent project and is not affiliated with Riot Games.
