"""Validate an offline Production publish and copy it to a new private package.

No building, publishing, app launch, launcher retargeting or dependency acquisition
occurs here. The previous Fidelity-r1 package and interrupted targets are retained.
Shared fidelity asset validation lives in build_fidelity_package.py.
"""
import argparse
from collections import Counter
from datetime import datetime, timezone
import importlib.util
import json
from pathlib import Path
import shutil


_base_path = Path(__file__).with_name("build_fidelity_package.py")
_spec = importlib.util.spec_from_file_location("mvm_fidelity_package", _base_path)
base = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(base)

PASS_NAME = "production-pass-20261018"
PRIOR_NAME = "VALORANT-MVM-Cinematic-Handoff-20261018-Fidelity-r1"
PRIOR_DLL_SHA256 = "97bd91d27b9ca92c3a6f4451921947da3b4f0fc448a92f60e76bc97ba60ebceb"
DEFAULT_NAME = "VALORANT-MVM-Cinematic-Handoff-20261018-Production-r1"
HANDOFF = "HANDOFF-20261018-PRODUCTION.md"
NEW_PINS = {
    "source-alpha/source-alpha-bindings.json": ("SourceAlphaBindings.cs", "ManifestSha256"),
    "source-alpha/source-alpha-additional-bindings.json": ("SourceAlphaBindings.cs", "AdditionalManifestSha256"),
    "source-alpha-textures/source-alpha-texture-bindings.json": ("SourceTextureBindings.cs", "AlphaTextureManifestSha256"),
    "source-abilities/cover-manifest.json": ("IsoCoverPresentation.cs", "ManifestSha256"),
    "source-weapon-state/weapon-inspections.json": ("RecordedInspections.cs", "DataSha256"),
}
MEDIA_FILES = ("ffmpeg.exe", "ffprobe.exe", "FFMPEG-LICENSE.txt")
base.REQUIRED_FILES += tuple(NEW_PINS) + tuple("media/" + name for name in MEDIA_FILES)
base.RUNTIME_PINS = {**base.RUNTIME_PINS, **NEW_PINS}
# Both are diagnostic A/B switches: a parent benchmark shell must not accidentally
# leave the normal candidate on the slower historical traversal/intersection path.
base.EXTRA_DIAGNOSTIC_RESETS |= {"MVM_TRACE_FAST_BVH", "MVM_TRACE_PACKED_TRIANGLES"}
# R9 route metadata includes local audit origins. These are not runtime resources;
# relative evidence descriptors and every ordinary {file,sha256} ref stay checked.
base.PROVENANCE_KEYS |= {"montage_origin", "selection_source", "playback_rate_source", "source_script",
                         "source_zoom_manager", "source_zoom_script"}

START_HERE = """# VALORANT Movie Maker — Production candidate (2026-10-18)

Open **Start VALORANT Movie Maker.cmd**, then open or create a `.mvmcine` project.
Keep the complete `app` folder together. Your existing projects, bindings and renders
remain outside this package; the previous Fidelity-r1 package is preserved.

- **Work area:** place a start and an end marker on the timeline. Clip rendering uses
  that marked replay interval. The start is included and the end is excluded, so a
  one-second work area at 24 fps renders 24 frames. The saved project retains its markers.
- **Video:** choose MP4 for a finished H.264 movie, or explicitly choose a PNG sequence.
  Enter a custom frame rate, including rational values such as `30000/1001`. Still images
  remain PNG. Encoding uses the bundled `media/ffmpeg.exe`.
- **Preview:** use the explicit preview in the Render window before exporting. Preview
  settings and cancellation belong to that job. Read **PRODUCTION-PASS.md** for the
  tested routing, cancellation and performance behavior of this exact copied candidate.
- **Viewport and lighting:** choose Wireframe, Solid, Material or Lit for interactive
  playback. These display modes do not lower final-export quality. The composition
  controls expose a custom sun and fog; their neutral defaults retain the normal scene.
- **Playback:** the saved Play/Pause binding works in Player and Shot views as well as
  Free camera. Typing in text fields retains ordinary text editing.
- **Audio:** an optional user-provided WAV recording or soundtrack can be aligned with
  replay time, previewed and muxed into MP4. This does not reconstruct native game SFX.

This remains an offline reconstruction, not verified 1:1 native replay or gameplay
footage parity. The Iso cover walls use recovered geometry with a static colour subset
and an inferred phase window; the native procedural shader and exact intro linkage
remain unavailable. Recorded inspect intervals do not establish complete native graphs.
The tracer uses compute rendering and does not claim hardware RT acceleration.

**PRODUCTION-PASS.md** records current acceptance and remaining limits. Inherited
**FIDELITY-COVERAGE.md** describes the earlier research checkpoint. `BUILD-MANIFEST.json`
pins every copied app file and the canonical source files. The included FFmpeg tools
have their license in `app/media/FFMPEG-LICENSE.txt`.
"""


def validate_production(published, source, media_source):
    """Keep the older deep asset checks, then enforce this pass's extra contracts."""
    pins, files = base.validate_published(published, source)
    replay_pin = pins["playback-data/owned.vrf"]
    scene_pin = pins["playback-data/B Site Replay Slice.glb"]

    def checked(directory, name, expected):
        path = base.bundled_path(directory, name)
        base.require_file(path)
        if base.sha(path) != expected.lower():
            raise ValueError(f"Production resource changed: {name}")

    roles = {}
    for relative, count in (("source-alpha/source-alpha-bindings.json", 82),
                            ("source-alpha/source-alpha-additional-bindings.json", 4)):
        document = base.read_json(published / relative)
        entries = document.get("Bindings", [])
        if document.get("SceneSha256") != scene_pin or len(entries) != count:
            raise ValueError(f"Source alpha scene/coverage mismatch: {relative}")
        for item in entries:
            name, mode = item["Material"], item["Mode"]
            if name in roles or mode not in {"Masked", "Translucent"} or not 0 < item["Clip"] < 1:
                raise ValueError(f"Invalid or duplicate alpha material: {name}")
            checked(published / "source-alpha", item["MaterialFile"], item["MaterialSha256"])
            roles[name] = mode

    textures = base.read_json(published / "source-alpha-textures/source-alpha-texture-bindings.json")
    entries = textures.get("Bindings", [])
    if (textures.get("SceneSha256") != scene_pin or len(entries) != 88
            or len({item["Material"] for item in entries}) != 88):
        raise ValueError("Source alpha texture scene/coverage mismatch")
    for item in entries:
        mode = item["EffectiveBlendMode"]
        if mode not in {1, 2}:
            raise ValueError("Alpha texture lost its nonopaque source role")
        if any(p.get("GlbAlphaMode") == "OPAQUE" for p in item.get("Provenance", [])):
            if roles.get(item["Material"]) != ("Translucent" if mode == 2 else "Masked"):
                raise ValueError("Alpha texture has no matching recovered source alpha role")
        checked(published / "source-alpha-textures", item["File"], item["Sha256"])

    cover = base.read_json(published / "source-abilities/cover-manifest.json")
    if (cover.get("schema") != "mvm-iso-cover-assets-1"
            or cover.get("source_ability_data_sha256") != pins["source-abilities/ability-data.json"]
            or cover.get("native_emitter") != "Wall Background"
            or cover.get("native_named_material_slot") != "Wall1"
            or cover.get("model", {}).get("triangles") != 2704
            or cover.get("model", {}).get("parts") != 1
            or len(cover.get("sources", [])) != 16):
        raise ValueError("Iso cover resource/source contract changed")
    timing = cover.get("timing", {})
    if (timing.get("anchor") != "inferred_first_recorded_realm_sample_not_actor_spawn"
            or timing.get("visibility_start_relative_ms") != 880
            or timing.get("visibility_end_relative_ms") != 4300):
        raise ValueError("Iso cover lost its explicit inferred phase contract")
    for item in [cover["model"], *cover["sources"]]:
        checked(published / "source-abilities", item["file"], item["sha256"])

    inspect = base.read_json(published / "source-weapon-state/weapon-inspections.json")
    if (inspect.get("schema") != "mvm-recorded-inspection-1"
            or inspect.get("source_replay_sha256") != replay_pin
            or inspect.get("duration_ms") != 1016006
            or inspect.get("effect_count") != 398 or len(inspect.get("effects", [])) != 398
            or inspect.get("distinct_start_group_count") != 300
            or inspect.get("native_class_count") != 25):
        raise ValueError("Recorded inspection replay/coverage contract changed")

    pov = base.read_json(published / "source-pov/pov-manifest.json")
    extension = pov.get("r9_extension", {})
    if (extension.get("base_manifest_sha256") != "a1104f918632c44bd7f56f156900ae9d4e18be322ee4f1c5120e5c451850a9f5"
            or extension.get("base_animation_bytes") != 122767816
            or extension.get("base_animation_sha256") != "22b128b63566bf1bd1bbb0ac8d2fdcc4405a608e92d1c207bcacf8760a9db911"):
        raise ValueError("Production requires the r9 inspect/sight extension on the preserved corrected r8 pack")
    # Existing source clips intentionally appear under several state/slot aliases
    # and gun/gun_core targets. The sampler resolves native references by target
    # plus name; globally unique names are neither its schema nor its contract.
    aliases = {(item["name"], item["target"]) for item in pov["clips"]}
    if len(pov["clips"]) != 694:
        raise ValueError("Final Production r9 pack must preserve all 694 source clip alias entries")
    routes = pov.get("native_inspect_routes", [])
    recorded_counts = Counter(effect["package"] for effect in inspect["effects"])
    if (len(routes) != 25
            or len({route.get("effect_package") for route in routes}) != 25
            or {route.get("effect_package") for route in routes} != {effect["package"] for effect in inspect["effects"]}
            or any(route.get("recorded_effect_starts") != recorded_counts[route["effect_package"]] for route in routes)):
        raise ValueError("R9 does not cover the exact 25 recorded inspection effect packages")
    segments = [(role, segment) for route in routes for role in ("arms", "gun_core", "gun")
                for segment in (route.get(role) or {}).get("segments", [])]
    if len(segments) != 42 or any((segment.get("clip"), role) not in aliases for role, segment in segments):
        raise ValueError("R9 inspection segments do not resolve to the native runtime aliases")
    circle = [layer for layer in pov.get("native_cosmetic_layers", [])
              if layer.get("variant_key") == "3edcba769f808f6c4dd9"]
    if (len(circle) != 1 or (circle[0].get("post_action_additive_gun"), "gun") not in aliases
            or not pov.get("native_inspect_source_profiles")):
        raise ValueError("R9 Circle graph layer or inspection source profile is missing")
    sights = pov.get("native_sight_accessories", [])
    sight_extension = pov.get("r9_sight_extension", {})
    if (sight_extension.get("base_manifest_sha256") != "dfc569660e2187bd2aa000d7c7d1cab06a4da4e4b10c99de8fed0847f9a5350f"
            or sight_extension.get("base_animation_bytes") != 139099056
            or sight_extension.get("base_animation_sha256") != "cf5f148727d7f1580f263dc8b4f630e31ccfa9b4c326f9cd55ff089fccf56a4d"
            or sight_extension.get("base_aliases_preserved") != 693
            or len(sights) != 1):
        raise ValueError("Final Production r9 pack requires its preserved native sight extension")
    sight = sights[0]
    if (sight.get("variant_key") != "3edcba769f808f6c4dd9" or sight.get("weapon_code") != "AK"
            or sight.get("socket") != "Reflex" or sight.get("root_bone") != "Root"
            or sight.get("visibility_threshold") != .25 or sight.get("clip_target") != "sight"
            or sight.get("open_idle_clip") != "GN_Core_RedDot_Circle_Open_Idle"
            or not sight.get("rig") or not sight.get("materials") or not sight.get("skeleton_definition")):
        raise ValueError("Circle native sight lost its source rig/material/attachment contract")
    optic = [clip for clip in pov["clips"] if clip["name"] == sight["open_idle_clip"]]
    if len(optic) != 1 or optic[0].get("target") != "sight":
        raise ValueError("Circle OpenIdle must resolve to its separate native sight target")

    # Use the staged local tools already selected for this pass. Never download or
    # execute tools while packaging, and never accept a different PATH encoder.
    for name in MEDIA_FILES:
        staged = base.bundled_path(media_source, name)
        base.require_file(staged)
        expected = base.sha(staged)
        checked(published / "media", name, expected)
        pins["media/" + name] = expected
        if name.endswith(".exe"):
            with staged.open("rb") as stream:
                if stream.read(2) != b"MZ":
                    raise ValueError(f"Bundled media tool is not a Windows executable: {name}")
    if "GNU GENERAL PUBLIC LICENSE" not in (media_source / "FFMPEG-LICENSE.txt").read_text(encoding="utf-8-sig"):
        raise ValueError("The staged FFmpeg license is missing its license text")
    return pins, files


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pass_root", type=Path)
    parser.add_argument("--name", default=DEFAULT_NAME)
    parser.add_argument("--published", type=Path)
    parser.add_argument("--source", type=Path, default=Path(__file__).resolve().parent / "desktop")
    parser.add_argument("--preflight-only", action="store_true")
    args = parser.parse_args()
    work, source = args.pass_root.resolve(), args.source.resolve()
    if work.name != PASS_NAME:
        raise ValueError(f"Expected the isolated Production pass directory: {PASS_NAME}")
    prior = work.parent / PRIOR_NAME
    target = work.parent / base.package_name(args.name)
    published = (args.published or work / "build/published-r1").resolve()
    handoff = Path(__file__).resolve().parents[2] / HANDOFF
    if target.exists():
        raise FileExistsError(f"Package target already exists; it will not be overwritten: {target}")
    base.require_file(prior / "app" / base.DLL)
    if base.sha(prior / "app" / base.DLL) != PRIOR_DLL_SHA256:
        raise ValueError("Preserved Fidelity-r1 package identity changed")
    for file in (handoff, work / "PLAN.md", prior / "FIDELITY-COVERAGE.md",
                 prior / "Start VALORANT Movie Maker (path-traced export).cmd"):
        base.require_file(file)
    pins, files = validate_production(published, source, work / "media/runtime")
    launch = base.launcher_text(prior, source).replace("Required fidelity data", "Required Production data")
    dll_sha = next(item["Sha256"] for item in files if item["Path"] == "app/" + base.DLL)
    if dll_sha == PRIOR_DLL_SHA256:
        raise ValueError("Published DLL is still the preserved Fidelity-r1 build")
    if args.preflight_only:
        print(json.dumps({"Preflight": "passed", "Target": str(target), "DllSha256": dll_sha,
                          "AppFiles": len(files), "AssetManifestSha256": pins}, indent=2))
        return

    # No package mutation occurs before all validation and the preserved-build check.
    exclusions = base.EXCLUDED_PRIOR | {"PRODUCTION-PASS.md", "PRODUCTION-PLAN.md"}
    shutil.copytree(prior, target, ignore=lambda folder, names: [
        name for name in names if Path(folder) == prior and name in exclusions])
    shutil.copytree(published, target / "app")
    (target / "Start VALORANT Movie Maker.cmd").write_text(launch, encoding="utf-8", newline="\r\n")
    (target / "START HERE.md").write_text(START_HERE, encoding="utf-8")
    shutil.copyfile(handoff, target / "PRODUCTION-PASS.md")
    shutil.copyfile(work / "PLAN.md", target / "PRODUCTION-PLAN.md")
    shutil.copyfile(prior / "FIDELITY-COVERAGE.md", target / "FIDELITY-COVERAGE.md")
    actual = {"app/" + p.relative_to(target / "app").as_posix()
              for p in (target / "app").rglob("*") if p.is_file()}
    if actual != {item["Path"] for item in files}:
        raise ValueError("Copied app file set changed; preserve the target for inspection")
    for item in files:
        path = base.bundled_path(target, item["Path"])
        if path.stat().st_size != item["Bytes"] or base.sha(path) != item["Sha256"]:
            raise ValueError(f"Copied application file differs: {item['Path']}")
    code = [{"Path": p.relative_to(source).as_posix(), "Sha256": base.sha(p)}
            for p in sorted(source.rglob("*")) if p.is_file()
            and p.suffix.lower() in {".cs", ".xaml", ".csproj", ".py", ".props", ".targets"}
            and not {"bin", "obj"}.intersection(p.relative_to(source).parts)]
    manifest = {
        "Schema": "mvm-private-production-package-1", "CreatedUtc": datetime.now(timezone.utc).isoformat(),
        "PriorPackage": PRIOR_NAME, "PriorDllSha256": PRIOR_DLL_SHA256, "DllSha256": dll_sha,
        "SourcePass": str(work), "PublishedInput": str(published),
        "SourceCode": "development/dolly-20261018/desktop", "SourceDirectory": str(source),
        "SourceCodeFiles": code, "AssetManifestSha256": pins,
        "PackagingSources": [{"Path": str(p), "Sha256": base.sha(p)}
                             for p in (Path(__file__).resolve(), _base_path.resolve())],
        "SourcePlanSha256": base.sha(work / "PLAN.md"),
        "Files": files, "BuildFileCount": len(files), "AllCopiedAppHashesVerified": True,
        "CopiedPackageVerification": "pending; run native Production and regression acceptance on this exact DLL",
        "InheritedEvidenceIsHistorical": True,
        "FidelityClaim": "Offline reconstruction; native replay and gameplay footage parity unverified",
        "AudioScope": "User-supplied WAV alignment/mix/mux; native game SFX availability and coverage require separate evidence",
    }
    (target / "BUILD-MANIFEST.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(target)
    print("DLL", dll_sha, "files", len(files))


if __name__ == "__main__":
    main()
