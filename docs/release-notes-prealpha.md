# Valorant Director 0.1.0 pre-alpha

DRAFT. Every [TO CONFIRM] needs a tested answer before this is published. The name in brackets is the work it depends on.

This is the first public version. Valorant Director opens a VALORANT replay as a 3D scene. You place a camera, set the light and render a picture or a clip. It is unfinished, and parts of it will break.

## What you need

- Windows 10 or 11, 64-bit. [TO CONFIRM, package: tested on Windows ___]
- A graphics card with OpenGL 4.6. Path tracing also needs bindless textures. [TO CONFIRM, coordinator: tested on ___]
- [TO CONFIRM, package: ___ GB of memory. Development uses 16 GB.]
- VALORANT installed on the same PC, and a replay of your own.
- 15 GB of free disk space to prepare a map.

No game files, maps, agents, sounds or replays are in the download. The app makes what it needs from your own installation, on your PC, with the game closed.

## How to start

1. Unzip the whole folder to a place you can write to. [TO CONFIRM, package: file name ___, size ___, SHA-256 ___]
2. Open `Start Valorant Director.cmd`. If the .NET 10 Desktop Runtime is missing, it offers to get it from Microsoft. [TO CONFIRM, package: still true, or the runtime is in the download]
3. Windows may warn about an unknown publisher, because the app is not signed. [TO CONFIRM, package: exact message on a clean PC]
4. Choose your replay on the start screen. Director reads the match. [TO CONFIRM, coordinator: a match took ___ on ___]
5. Close VALORANT and choose **Prepare this match**. It makes the map, the agents and guns, the skins, the abilities and the sounds this PC still lacks. [TO CONFIRM, coordinator: each part took ___ on ___]
6. Open the match, create a project and render.

## What was tested

- Maps built from an installed game and opened in the Studio: [TO CONFIRM, maps: list each map with the game patch]. **Prepare map** offers thirteen maps. Any map not in this list is marked as not tested in the app.
- Replays: [TO CONFIRM, replay: list each patch that was prepared and opened, with the number of matches]. The decoder knows patches up to 13.11.
- A whole run on a PC that never had the project on it, from the download to a finished clip: [TO CONFIRM, package: yes or no, on what PC].

## What does not work yet

- After a game update, replays from the new patch do not open until the decoder is updated.
- Matches with more than ten players and deathmatch cannot be prepared.
- Shots, reloads, drawn guns, footsteps, skins, abilities and the spike have sounds. Voices, the announcer, spike beeps and the sounds of hits and kills have none. You can add your own audio file.
- Many agent abilities are missing or simplified. [TO CONFIRM, coordinator: the ones people will notice first]
- How players move between recorded positions is partly guessed: run cycles, some reloads and some weapon states.
- Materials and light come close to the game but do not match it.
- H.265, ProRes and videos on in-world screens need your own `ffmpeg.exe`. MP4 (H.264), PNG and EXR do not.
- **Play yourself** needs Strafe Studio, which is not in this download. [TO CONFIRM, package]
- There is no automatic update. **Updates** on the start screen opens the release page.

## If something goes wrong

Open a bug report on GitHub with your app version, graphics card, VALORANT patch and the log. The form says where to find each of them. Please do not attach replays, because they hold data about everyone in the match.

## Licence

GPL-3.0-or-later. The source of this version is [TO CONFIRM, coordinator: tag and commit]. Licences of the parts by others are in `THIRD_PARTY_NOTICES.md`.

Valorant Director was created under Riot Games' "Legal Jibber Jabber" policy using assets owned by Riot Games. Riot Games does not endorse or sponsor this project. It is an independent project and is not affiliated with Riot Games.
