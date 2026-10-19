"""Validate an offline fidelity publish, then create a new private package.

This script does not publish, build, run the application, or change repo launchers.
An interrupted copy is deliberately retained for inspection; no target is overwritten.
"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import shutil


PRIOR_NAME = "VALORANT-MVM-Cinematic-Handoff-20261018-AnimationStudio-r2"
PRIOR_DLL_SHA256 = "8f1d6823ec6002f5ac325cfa4495588120c4a4b0c5fdab62ad15dabaa42beb56"
PASS_NAME = "fidelity-audit-20261018"
DEFAULT_NAME = "VALORANT-MVM-Cinematic-Handoff-20261018-Fidelity-r1"
DLL = "VALORANT-MVM-Dolly-Trial.dll"
EXE = "VALORANT-MVM-Dolly-Trial.exe"
HANDOFF = "HANDOFF-20261018-FIDELITY.md"
EXCLUDED_PRIOR = {
    "app", "final-verification", "BUILD-MANIFEST.json", "START HERE.md",
    "PLAYER-VISIBILITY-PASS.md", "ANIMATION-STUDIO-PASS.md", "FIDELITY-PASS.md",
    "FIDELITY-COVERAGE.md",
}
REQUIRED_FILES = (
    EXE, DLL, "VALORANT-MVM-Dolly-Trial.deps.json",
    "VALORANT-MVM-Dolly-Trial.runtimeconfig.json", "playback-data/owned.vrf",
    "playback-data/B Site Replay Slice.glb", "source-pov/pov-manifest.json",
    "source-pov/pov-animations.bin", "source-pov/native-state-bindings.json",
    "source-pov/pov-recoil-profiles.json", "source-pov/custom-clip-bindings.json",
    "source-pov/custom-action-graph.json", "source-players/players-manifest.json",
    "source-players/weapons/weapons-manifest.json", "source-match/match-data.json",
    "source-match/player-tracks.bin", "source-match/gunfire.json", "source-match/manifest.json",
    "source-colour/source-colour-bindings.json", "source-cosmetics/cosmetic-manifest.json",
    "source-cosmetics/cosmetic-data.json", "source-abilities/ability-data.json",
    "source-abilities/assets-manifest.json", "source-weapon-state/weapon-state-data.json",
    "source-movement-state/movement-state-data.json", "source-effects/native-muzzle-profiles.json",
    "source-effects/materials-manifest.json",
)
# Read the same pins as the application rather than accepting a newly hashed but
# incompatible manifest. In particular, r7 cannot accidentally be packaged as r8.
RUNTIME_PINS = {
    "playback-data/owned.vrf": ("ReplayClip.cs", "ExpectedReplaySha256"),
    "playback-data/B Site Replay Slice.glb": ("ReplayClip.cs", "ExpectedSceneSha256"),
    "source-pov/pov-manifest.json": ("PovRigAnimation.cs", "ManifestSha256"),
    "source-colour/source-colour-bindings.json": ("SourceTextureBindings.cs", "ColourManifestSha256"),
    "source-cosmetics/cosmetic-manifest.json": ("PresentationBindings.cs", "CosmeticManifestSha256"),
    "source-cosmetics/cosmetic-data.json": ("CosmeticData.cs", "DataSha256"),
    "source-abilities/ability-data.json": ("AbilityData.cs", "DataSha256"),
    "source-abilities/assets-manifest.json": ("AbilityPresentation.cs", "ManifestSha256"),
    "source-weapon-state/weapon-state-data.json": ("RecordedWeaponState.cs", "DataSha256"),
    "source-movement-state/movement-state-data.json": ("RecordedMovementState.cs", "DataSha256"),
    "source-effects/native-muzzle-profiles.json": ("NativeMuzzleProfiles.cs", "DataSha256"),
    "source-effects/materials-manifest.json": ("NativeMuzzlePresentation.cs", "MaterialManifestSha256"),
}
PROVENANCE_KEYS = {"source", "sources", "source_files", "provenance", "inputs", "source_job", "source_provenance"}
EXTRA_DIAGNOSTIC_RESETS = {
    "MVM_OFFSCREEN", "MVM_PLAYERS_ONLY_GUID", "MVM_PROFILE_HIDE_VIEWMODEL",
    "MVM_PROFILE_FREEZE_VIEWMODEL", "MVM_PROFILE_FLAT_SHADER", "MVM_PROFILE_SKIP_WORLD",
    "MVM_RENDER_NO_VIEWMODEL", "MVM_ACTOR_STATIC_POSE", "MVM_ACTOR_ROOT_AS_FEET",
    "MVM_LEGACY_VIEWER", "MVM_STARTUP_LEGACY", "MVM_LIGHTMAP_DEBUG", "MVM_TRACE_DEBUG_GREY",
    "MVM_TRACE_SHAFTS_ONLY", "MVM_TRACE_CAMERA", "MVM_TRACE_CAMERA_ANGLES",
    "MVM_TRACE_CULL_FLIP", "MVM_GPU_LEGACY_FLIP_V", "MVM_VIEWMODEL_FLAT_NORMALS",
    "MVM_AK_SHOW_OPTIC", "MVM_STAGE_EAGER_CULL",
}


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


def bundled_path(root, relative):
    """Reject traversal, Windows drives/UNC paths and resolved link escapes."""
    if not isinstance(relative, str) or not relative or ":" in relative:
        raise ValueError(f"Invalid bundled path: {relative!r}")
    windows = PureWindowsPath(relative)
    path = (root / Path(*windows.parts)).resolve()
    if windows.is_absolute() or windows.drive or windows.root or not path.is_relative_to(root.resolve()):
        raise ValueError(f"Bundled reference escapes its asset directory: {relative!r}")
    return path


def source_pin(source, file, name):
    text = (source / file).read_text(encoding="utf-8-sig")
    matches = re.findall(r'\bconst\s+string\s+' + re.escape(name) + r'\s*=\s*"([a-fA-F0-9]{64})"', text)
    if len(matches) != 1:
        raise ValueError(f"Expected exactly one canonical runtime pin: {file}:{name}")
    return matches[0].lower()


def validate_published(published, source):
    for relative in REQUIRED_FILES:
        require_file(bundled_path(published, relative))
    hashes = {}

    def checked_hash(path):
        if path not in hashes:
            require_file(path)
            hashes[path] = sha(path)
        return hashes[path]

    def pin(root, relative, expected, label):
        if not isinstance(expected, str) or not re.fullmatch(r"[a-fA-F0-9]{64}", expected):
            raise ValueError(f"Invalid SHA-256 in {label}")
        path = bundled_path(root, relative)
        if checked_hash(path) != expected.lower():
            raise ValueError(f"Pinned package input changed: {label} ({relative})")

    def refs(root, value, label):
        if isinstance(value, dict):
            if value.get("file") is not None and "sha256" in value:
                pin(root, value["file"], value["sha256"], label)
            for key, child in value.items():
                if key not in PROVENANCE_KEYS and not key.endswith("_provenance"):
                    refs(root, child, f"{label}.{key}")
        elif isinstance(value, list):
            for index, child in enumerate(value):
                refs(root, child, f"{label}[{index}]")

    asset_pins = {}
    for relative, (file, name) in RUNTIME_PINS.items():
        expected = source_pin(source, file, name)
        pin(published, relative, expected, f"{file}:{name}")
        asset_pins[relative] = expected
    replay_pin = asset_pins["playback-data/owned.vrf"]
    scene_pin = asset_pins["playback-data/B Site Replay Slice.glb"]

    pov = read_json(published / "source-pov/pov-manifest.json")
    if (pov.get("schema") != "mvm-pov-rigs-1" or len(pov.get("agents", [])) != 8
            or len(pov.get("weapons", [])) != 15 or not pov.get("clips")
            or len(pov.get("native_clip_routes", [])) != 62 or not pov.get("r8_extension")):
        raise ValueError("POV manifest must contain the final r8 native cosmetic/action extension")
    for key in ("animation_binary", "bindings", "agents", "weapons", "recoil_profiles",
                "native_clip_binding_inventory", "native_action_graph", "native_clip_routes", "native_recoil_curves"):
        if key not in pov:
            raise ValueError(f"POV runtime section is missing: {key}")
    refs(published / "source-pov", pov, "pov")

    colour = read_json(published / "source-colour/source-colour-bindings.json")
    if colour.get("SceneSha256") != scene_pin or len(colour.get("Bindings", [])) != 455:
        raise ValueError("Source colour repair does not target all 455 recorded-scene materials")
    for i, entry in enumerate(colour["Bindings"]):
        pin(published / "source-colour", entry["File"], entry["Sha256"], f"colour.Bindings[{i}]")

    cosmetics = read_json(published / "source-cosmetics/cosmetic-manifest.json")
    data = read_json(published / "source-cosmetics/cosmetic-data.json")
    variants = cosmetics.get("variants", [])
    keys = [v.get("key") for v in variants]
    if (cosmetics.get("schema") != "mvm-cosmetic-rigs-1" or len(keys) != 62
            or len(set(keys)) != 62 or any(v.get("asset_status") != "source-rig-exported" for v in variants)):
        raise ValueError("The exact 62 cosmetic variants are not all native source rigs")
    if (data.get("schema") != "mvm-source-cosmetics-1" or len(data.get("weapons", [])) != 257
            or len(data.get("players", [])) != 10 or len(data.get("asset_tuples", [])) != 62):
        raise ValueError("Recorded cosmetics data has an unexpected replay coverage contract")
    refs(published / "source-cosmetics", variants, "cosmetics.variants")
    refs(published / "source-cosmetics", cosmetics["native_contexts"], "cosmetics.native_contexts")

    abilities = read_json(published / "source-abilities/assets-manifest.json")
    if abilities.get("schema") != "mvm-ability-assets-1" or len(abilities.get("models", [])) != 3:
        raise ValueError("Native Iso resource subset must include arena, orb and shield assets")
    refs(published / "source-abilities", abilities["models"], "abilities.models")
    schemas = {
        "source-abilities/ability-data.json": "mvm-ability-data-1",
        "source-weapon-state/weapon-state-data.json": "mvm-recorded-weapon-state-1",
        "source-movement-state/movement-state-data.json": "mvm-recorded-movement-modes-1",
        "source-effects/native-muzzle-profiles.json": "mvm-native-muzzle-profiles-1",
    }
    for relative, schema in schemas.items():
        document = read_json(published / relative)
        if document.get("schema") != schema or document.get("source_replay_sha256") != replay_pin:
            raise ValueError(f"Recorded source schema/replay mismatch: {relative}")
    if data.get("source_replay_sha256") != replay_pin:
        raise ValueError("Cosmetic data targets a different replay")
    effects = read_json(published / "source-effects/materials-manifest.json")
    if effects.get("schema") != "mvm-native-effect-materials-1" or not effects.get("materials"):
        raise ValueError("Native muzzle material subset is missing")
    for key in ("materials", "textures", "metadata"):
        refs(published / "source-effects", effects.get(key, []), f"effects.{key}")

    players = read_json(published / "source-players/players-manifest.json")
    weapons = read_json(published / "source-players/weapons/weapons-manifest.json")
    if players.get("schema") != "mvm-player-assets-1" or len(players.get("agents", [])) != 8:
        raise ValueError("Player body asset manifest has an unsupported contract")
    refs(published / "source-players", players, "players")
    if weapons.get("schema") != "mvm-static-weapons-1" or len(weapons.get("weapons", [])) != 15:
        raise ValueError("Third-person fallback weapon manifest has an unsupported contract")
    refs(published / "source-players/weapons", weapons["weapons"], "third_person_weapons")
    if read_json(published / "source-match/match-data.json").get("schema") != "mvm-match-data-1":
        raise ValueError("Whole-match source data has an unsupported schema")

    # Every app byte is pinned before copying, then checked again after copying.
    files = []
    for file in sorted(published.rglob("*")):
        if file.is_symlink() or not file.resolve().is_relative_to(published):
            raise ValueError(f"Published input contains a link/escape: {file}")
        if file.is_file():
            files.append({"Path": "app/" + file.relative_to(published).as_posix(),
                          "Bytes": file.stat().st_size, "Sha256": checked_hash(file)})
    return asset_pins, files


def launcher_text(prior, source):
    text = (prior / "Start VALORANT Movie Maker.cmd").read_text(encoding="utf-8-sig")
    anchor = 'set "MVM_APP=%~dp0app"'
    if (text.count(anchor) != 1 or text.count('if "%~1"=="" (') != 1
            or f'set "MVM_EXE=%MVM_APP%\\{EXE}"' not in text
            or 'if not exist "%MVM_APP%\\source-match\\match-data.json" (' not in text):
        raise ValueError("Prior launcher guards or application identity changed")
    # Parent processes may carry diagnostic A/B variables. Clear feature-off flags
    # without disturbing the alternate launcher's selected traced-export quality.
    resets = set(EXTRA_DIAGNOSTIC_RESETS)
    for file in source.glob("*.cs"):
        resets.update(re.findall(r"\bMVM_[A-Z0-9_]+_OFF\b", file.read_text(encoding="utf-8-sig")))
    lines = [line for line in text.splitlines()
             if not any(line.casefold().startswith(f'set "{name}='.casefold()) for name in resets)]
    text = "\n".join(lines) + "\n"
    text = text.replace(anchor, "rem Restore normal feature visibility after diagnostic runs.\n" +
                        "".join(f'set "{name}="\n' for name in sorted(resets)) + anchor, 1)
    guards = []
    for relative in REQUIRED_FILES:
        windows_path = relative.replace("/", "\\")
        guard = f'if not exist "%MVM_APP%\\{windows_path}" ('
        if guard not in text:
            guards.append(f'{guard}\n  echo Required fidelity data is missing: {windows_path}\n'
                          '  pause\n  exit /b 1\n)\n')
    return text.replace('if "%~1"=="" (', "".join(guards) + 'if "%~1"=="" (', 1)


START_HERE = """# VALORANT Movie Maker — fidelity candidate (2026-10-18)

Open **Start VALORANT Movie Maker.cmd**, then create or open a `.mvmcine` project.
Keep the complete `app` folder together. Existing projects and keybinds remain supported.

- **Player camera:** select the player for recorded camera/equipment state, their agent arms and the recorded skin/level/chroma where recovered. Recorded weapon ownership follows pickups. The current native animation graph and cosmetic shader coverage is documented in **FIDELITY-PASS.md**.
- **Timeline:** the selected player's lane contains that player's kills and deaths. **Tracks → Match events** enables a separate match-wide event lane.
- **Look:** colour/framing changes preview in the viewport. Use **Preview render** for an explicit lighting/DOF preview and **Cancel preview** to stop it. The preview is bounded to 1280×720 and its own sample budget.
- **Render / F12:** select still, campath or player POV; resolution, quality and composition are available in the Render window. DOF needs a traced quality. A cancelled Render dialog leaves the saved composition unchanged.
- **Workspace:** drag tabs between the side/bottom docks or use their context menu. Campath editing lives under Camera; **Play cinematic** remains on the top toolbar. **View → Show campaths** shows authoring guides, which stay out of final exports.

F1 shows saved camera bindings. Defaults include right mouse + WASD to look/fly, Space/Ctrl up/down while flying, Shift/Alt faster/slower, Mouse 3 or K to add a key, Mouse 5 to play the cinematic, Backspace/Esc to stop and restore, and Ctrl+S to save. Player and Shot camera FOV controls are independent.

This is an offline reconstruction using local replay data and recovered assets. It does not establish 1:1 native replay parity. Some animation phases, recoil presentation, particles, shader graphs, death behavior and ability effects remain reconstructed or unsupported. The environment is still a partial B Site extraction, and output is PNG sequences without a reconstructed audio mix.

Read **FIDELITY-PASS.md** for the exact copied-package acceptance status and **FIDELITY-COVERAGE.md** for the wider audit. `BUILD-MANIFEST.json` pins every bundled app file; older inherited evidence describes historical checkpoints. The previous AnimationStudio-r2 package is preserved.
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pass_root", type=Path)
    parser.add_argument("--name", default=DEFAULT_NAME)
    parser.add_argument("--published", type=Path)
    parser.add_argument("--source", type=Path, default=Path(__file__).resolve().parent / "desktop")
    parser.add_argument("--preflight-only", action="store_true", help="Validate inputs without creating a package")
    args = parser.parse_args()
    work = args.pass_root.resolve()
    if work.name != PASS_NAME:
        raise ValueError(f"Expected the isolated fidelity pass directory: {PASS_NAME}")
    source = args.source.resolve()
    prior = work.parent / PRIOR_NAME
    target = work.parent / package_name(args.name)
    published = (args.published or work / "build/published-r1").resolve()
    handoff = Path(__file__).resolve().parents[2] / HANDOFF
    coverage = work / "research/FIDELITY-COVERAGE.md"
    if target.exists():
        raise FileExistsError(f"Package target already exists; it will not be overwritten: {target}")
    require_file(prior / "app" / DLL)
    if sha(prior / "app" / DLL) != PRIOR_DLL_SHA256:
        raise ValueError("Preserved AnimationStudio-r2 package identity changed")
    for file in (handoff, coverage, prior / "Start VALORANT Movie Maker (path-traced export).cmd"):
        require_file(file)
    asset_pins, files = validate_published(published, source)
    launch = launcher_text(prior, source)
    published_dll_sha = next(item["Sha256"] for item in files if item["Path"] == "app/" + DLL)
    if published_dll_sha == PRIOR_DLL_SHA256:
        raise ValueError("Published DLL is still the prior AnimationStudio-r2 build")
    if args.preflight_only:
        print(json.dumps({"Preflight": "passed", "Target": str(target),
                          "DllSha256": published_dll_sha, "AppFiles": len(files)}, indent=2))
        return
    # All input checks finish before this first package mutation.
    shutil.copytree(prior, target, ignore=lambda folder, names: [
        name for name in names if Path(folder) == prior and name in EXCLUDED_PRIOR
    ])
    shutil.copytree(published, target / "app")
    (target / "Start VALORANT Movie Maker.cmd").write_text(launch, encoding="utf-8", newline="\r\n")
    (target / "START HERE.md").write_text(START_HERE, encoding="utf-8")
    shutil.copyfile(handoff, target / "FIDELITY-PASS.md")
    shutil.copyfile(coverage, target / "FIDELITY-COVERAGE.md")
    actual_paths = {"app/" + file.relative_to(target / "app").as_posix()
                    for file in (target / "app").rglob("*") if file.is_file()}
    if actual_paths != {item["Path"] for item in files}:
        raise ValueError("Copied app file set changed after preflight; preserve this target for inspection")
    for item in files:
        file = bundled_path(target, item["Path"])
        if file.stat().st_size != item["Bytes"] or sha(file) != item["Sha256"]:
            raise ValueError(f"Copied application file differs from the published input: {item['Path']}")
    source_files = [{"Path": file.relative_to(source).as_posix(), "Sha256": sha(file)}
                    for file in sorted(source.rglob("*"))
                    if file.is_file() and file.suffix.lower() in {".cs", ".xaml", ".csproj"}
                    and not {"bin", "obj"}.intersection(file.relative_to(source).parts)]
    manifest = {
        "Schema": "mvm-private-fidelity-package-1", "CreatedUtc": datetime.now(timezone.utc).isoformat(),
        "PriorPackage": prior.name, "PriorDllSha256": PRIOR_DLL_SHA256,
        "DllSha256": published_dll_sha, "SourcePass": str(work), "PublishedInput": str(published),
        "SourceCode": "development/dolly-20261018/desktop", "SourceDirectory": str(source),
        "SourceCodeFiles": source_files, "AssetManifestSha256": asset_pins,
        "Files": files, "BuildFileCount": len(files), "AllCopiedAppHashesVerified": True,
        "CopiedPackageVerification": "pending; run native acceptance on this exact DLL",
        "InheritedEvidenceIsHistorical": True,
        "FidelityClaim": "Offline reconstruction; native replay and gameplay footage parity unverified",
    }
    (target / "BUILD-MANIFEST.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(target)
    print("DLL", published_dll_sha, "files", len(files))


if __name__ == "__main__":
    main()
