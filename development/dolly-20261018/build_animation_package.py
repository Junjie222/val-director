"""Package the private animation studio publish into a new, non-overwriting folder."""
import argparse
import hashlib
import json
import shutil
from pathlib import Path


PRIOR_NAME = "VALORANT-MVM-Cinematic-Handoff-20261018-Players-r2"
PRIOR_DLL_SHA256 = "db11b345f7eef6476badd6f5c8e9faded4642e3579a5a426a3e51c821a517faa"
DLL = "VALORANT-MVM-Dolly-Trial.dll"
EXE = "VALORANT-MVM-Dolly-Trial.exe"
POV_MANIFEST = "source-pov/pov-manifest.json"
EXCLUDED_PRIOR = {
    "app", "final-verification", "BUILD-MANIFEST.json", "START HERE.md",
    "PLAYER-VISIBILITY-PASS.md",
}
REQUIRED_FILES = (
    EXE, DLL, "VALORANT-MVM-Dolly-Trial.deps.json",
    "VALORANT-MVM-Dolly-Trial.runtimeconfig.json", "playback-data/owned.vrf",
    POV_MANIFEST, "source-pov/pov-animations.bin", "source-pov/native-state-bindings.json",
    "source-players/players-manifest.json", "source-players/weapons/weapons-manifest.json",
    "source-match/match-data.json", "source-match/player-tracks.bin",
    "source-match/gunfire.json", "source-match/manifest.json",
)


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_json(path):
    with path.open(encoding="utf-8-sig") as stream:
        return json.load(stream)


def require_file(path):
    if not path.is_file() or path.stat().st_size == 0:
        raise FileNotFoundError(f"Required package input is missing or empty: {path}")


def package_name(value):
    reserved = {"CON", "PRN", "AUX", "NUL"} | {
        f"{prefix}{number}" for prefix in ("COM", "LPT") for number in range(1, 10)
    }
    if (not value or value in {".", ".."} or any(c in value for c in '<>:"/\\|?*')
            or value.endswith((".", " ")) or value.split(".", 1)[0].upper() in reserved
            or any(ord(c) < 32 for c in value)):
        raise ValueError("Package name must be one valid Windows folder name")
    return value


def validate_published(published):
    for relative in REQUIRED_FILES:
        require_file(published / relative)
    for relative in ("source-pov/agents", "source-pov/weapons", "source-players/weapons"):
        folder = published / relative
        if not folder.is_dir() or not any(p.is_file() for p in folder.rglob("*")):
            raise FileNotFoundError(f"Required asset directory is missing or empty: {folder}")
    pov = read_json(published / POV_MANIFEST)
    if (pov.get("schema") != "mvm-pov-rigs-1" or not pov.get("agents")
            or not pov.get("weapons") or not pov.get("clips")):
        raise ValueError("Published first-person rig manifest has no supported rig/clip data")
    # Only runtime entries are walked: provenance and source_files can refer to the
    # original local export, while every rig, texture and attachment must be bundled.
    def validate_reference(entry, label):
        relative = Path(entry["file"])
        path = (published / "source-pov" / relative).resolve()
        if relative.is_absolute() or not path.is_relative_to((published / "source-pov").resolve()):
            raise ValueError(f"First-person {label} reference escapes source-pov")
        require_file(path)
        if sha(path) != entry["sha256"]:
            raise ValueError(f"First-person {label} no longer matches its manifest")

    def walk_references(value, label):
        if isinstance(value, dict):
            if "file" in value and "sha256" in value:
                validate_reference(value, label)
            for key, child in value.items():
                walk_references(child, f"{label}.{key}")
        elif isinstance(value, list):
            for index, child in enumerate(value):
                walk_references(child, f"{label}[{index}]")

    for key in ("animation_binary", "bindings", "agents", "weapons"):
        walk_references(pov[key], key)
    if read_json(published / "source-players/players-manifest.json").get("schema") != "mvm-player-assets-1":
        raise ValueError("Published player body manifest has an unsupported schema")
    weapons = read_json(published / "source-players/weapons/weapons-manifest.json")
    if weapons.get("schema") != "mvm-static-weapons-1" or not weapons.get("weapons"):
        raise ValueError("Published third-person weapon manifest has no supported weapon data")
    if read_json(published / "source-match/match-data.json").get("schema") != "mvm-match-data-1":
        raise ValueError("Published whole-match data has an unsupported schema")
    return {relative: sha(published / relative) for relative in (
        POV_MANIFEST, "source-players/players-manifest.json",
        "source-players/weapons/weapons-manifest.json", "source-match/manifest.json",
    )}


def launcher_text(prior):
    path = prior / "Start VALORANT Movie Maker.cmd"
    text = path.read_text(encoding="utf-8-sig")
    anchor = 'if not exist "%MVM_APP%\\source-match\\match-data.json" ('
    if anchor not in text or f'set "MVM_EXE=%MVM_APP%\\{EXE}"' not in text:
        raise ValueError("Prior launcher guards or application identity changed")
    guards = []
    for relative, message in (
        (POV_MANIFEST, "The matching first-person arms and animation data is missing."),
        ("source-pov/pov-animations.bin", "The recovered first-person clip samples are missing."),
        ("source-players/weapons/weapons-manifest.json", "The matching player weapon data is missing."),
        ("source-match/gunfire.json", "The recorded gunfire timeline is missing."),
    ):
        windows_path = relative.replace("/", "\\")
        guards.append(f'if not exist "%MVM_APP%\\{windows_path}" (\n  echo {message}\n  pause\n  exit /b 1\n)\n')
    text = text.replace(anchor, "".join(guards) + anchor, 1)
    text = text.replace('set "MVM_PLAYERS_OFF="', 'set "MVM_PLAYERS_OFF="\nset "MVM_SHOT_EFFECTS_OFF="', 1)
    return text


START_HERE = """# VALORANT Movie Maker — animation studio (2026-10-18)

Open **Start VALORANT Movie Maker.cmd**, then create or open a `.mvmcine` project.
Keep the `app` folder together. Existing projects and saved keybinds remain supported.

- **Shot camera:** fly around the recorded match, author campaths, and view animated players with matching equipped guns, gunfire and death transitions.
- **Player camera:** select a player in the strip for their recorded camera with matching recovered first-person arms and supported weapon animation. Missing POV, abilities and unsupported equipment receive no substitute gun.
- **Workspace:** drag the Campaths, Free camera, View, Look and Timeline tabs between the side and bottom docks. The layout is saved locally.
- **Look:** adjust exposure, white balance, contrast, saturation, bloom and vignette; framing and focus controls are available in the editor and Render window.
- **Render / F12:** export a still, active campath or player POV as PNGs, with raster and path-traced quality choices up to 4K. The path-traced launcher opens the same app with traced export selected.

Default camera controls (F1 shows your current bindings):

| Action | Control |
|---|---|
| Look / fly | Hold right mouse + WASD; Tab toggles fly mode |
| Up / down | Space / Ctrl while flying |
| Faster / slower | Shift / Alt while flying |
| Tilt | Z/C or Q/E |
| Add camera key | Mouse 3 or K; playback continues |
| Play / pause replay | N; Space also works in Player camera |
| Play cinematic | Mouse 5 |
| Stop and restore free camera | Backspace or Esc |
| Previous / next camera key | Page Up / Page Down |
| Save project | Ctrl+S |

Player positions, life intervals, camera samples, equipment class, shot times, attack vectors and linked damage points come from the owned replay. Meshes, rigs and animation clips come from recovered local assets. Animation selection and phase, body facing, attachment placement, default cosmetics, death presentation and gunfire appearance remain reconstructed. Miss tracers use an inferred range and create no invented impact point. Sampling gaps do not create continuous motion. The environment remains a partial B Site reconstruction; this is an offline local-file tool.

See **ANIMATION-STUDIO-PASS.md** and `final-verification/` for this package's verification and limits. `BUILD-MANIFEST.json` lists every bundled app file and its SHA-256. Inherited material notes and the `evidence/` folder describe earlier checkpoints.
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pass_root", type=Path)
    parser.add_argument("--name", default="VALORANT-MVM-Cinematic-Handoff-20261018-AnimationStudio")
    parser.add_argument("--published", type=Path)
    args = parser.parse_args()
    work = args.pass_root.resolve()
    prior = work.parent / PRIOR_NAME
    target = work.parent / package_name(args.name)
    published = (args.published or work / "build" / "published").resolve()
    # Complete preflight before copying metadata or creating the package directory.
    if target.exists():
        raise FileExistsError(f"Package target already exists; it will not be overwritten: {target}")
    require_file(prior / "app" / DLL)
    if sha(prior / "app" / DLL) != PRIOR_DLL_SHA256:
        raise ValueError("Prior Players-r2 package identity changed")
    asset_manifests = validate_published(published)
    launch = launcher_text(prior)
    require_file(prior / "Start VALORANT Movie Maker (path-traced export).cmd")
    published_dll_sha = sha(published / DLL)
    if published_dll_sha == PRIOR_DLL_SHA256:
        raise ValueError("Published DLL is still the prior Players-r2 build")
    shutil.copytree(prior, target, ignore=lambda folder, names: [
        name for name in names if Path(folder) == prior and name in EXCLUDED_PRIOR
    ])
    shutil.copytree(published, target / "app")
    (target / "Start VALORANT Movie Maker.cmd").write_text(launch, encoding="utf-8", newline="\r\n")
    (target / "START HERE.md").write_text(START_HERE, encoding="utf-8")
    files = [{"Path": file.relative_to(target).as_posix(), "Bytes": file.stat().st_size, "Sha256": sha(file)}
             for file in sorted((target / "app").rglob("*")) if file.is_file()]
    if sha(target / "app" / DLL) != published_dll_sha:
        raise ValueError("Copied application DLL differs from the published input")
    manifest = {
        "PriorPackage": prior.name, "PriorDllSha256": PRIOR_DLL_SHA256,
        "DllSha256": published_dll_sha, "SourcePass": str(work),
        "PublishedInput": str(published), "SourceCode": "development/dolly-20261018/desktop",
        "AssetManifestSha256": asset_manifests, "Files": files, "BuildFileCount": len(files),
    }
    (target / "BUILD-MANIFEST.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(target)
    print("DLL", manifest["DllSha256"], "files", manifest["BuildFileCount"])


if __name__ == "__main__":
    main()
