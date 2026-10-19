"""Build a fresh private player-visibility package; preserve the prior Dolly package."""
import argparse
import hashlib
import json
import shutil
from pathlib import Path


def sha(path):
    return hashlib.file_digest(path.open("rb"), "sha256").hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("pass_root", type=Path)
    parser.add_argument("--name", default="VALORANT-MVM-Cinematic-Handoff-20261018-Players")
    parser.add_argument("--published", type=Path)
    args = parser.parse_args()
    work = args.pass_root.resolve()
    prior = work.parent / "VALORANT-MVM-Cinematic-Handoff-20261018-Dolly"
    if Path(args.name).name != args.name:
        raise ValueError("Package name must be a folder name")
    target = work.parent / args.name
    published = (args.published or work / "build" / "published").resolve()
    dll = "VALORANT-MVM-Dolly-Trial.dll"
    if target.exists():
        raise FileExistsError(target)
    if sha(prior / "app" / dll) != "11bbc833a4b06777d82c7583c1143ae6d5a4357c053c8a85dcff500c8e73670d":
        raise ValueError("Prior Dolly package identity changed")
    for relative in (dll, "source-players/players-manifest.json", "source-players/weapons/weapons-manifest.json"):
        if not (published / relative).is_file():
            raise FileNotFoundError(published / relative)
    excluded = {"app", "final-verification", "BUILD-MANIFEST.json", "START HERE.md"}
    shutil.copytree(prior, target, ignore=lambda folder, names: [name for name in names if Path(folder) == prior and name in excluded])
    shutil.copytree(published, target / "app")
    launcher = target / "Start VALORANT Movie Maker.cmd"
    text = launcher.read_text(encoding="utf-8")
    text = text.replace('set "MVM_SOURCE_ACTOR_968=1"', 'set "MVM_SOURCE_ACTOR_968=1"\nset "MVM_PLAYERS_OFF="')
    anchor = 'if not exist "%MVM_APP%\\source-match\\match-data.json" ('
    if anchor not in text:
        raise ValueError("Launcher data guard changed")
    text = text.replace(anchor, 'if not exist "%MVM_APP%\\source-players\\players-manifest.json" (\n  echo The player body and weapon data is missing.\n  pause\n  exit /b 1\n)\n' + anchor)
    launcher.write_text(text, encoding="utf-8", newline="\r\n")
    intro = """# VALORANT Movie Maker — player visibility repair (2026-10-18)

Start with **Start VALORANT Movie Maker.cmd**. Existing .mvmcine projects remain supported.

- Shot camera shows recovered bodies for all alive players with recorded movement, plus matching equipped guns.
- Player camera shows the matching gun when its class is known. The original recorder weapon spans remain intact.
- Bodies and guns are included in raster and path-traced renders. Your POV body stays hidden; flying out reveals it.
- Details now has Camera, Free camera and View. Render remains in the toolbar and F12.

Recorded: position, life intervals, equipped weapon class and player camera. Reconstructed: body animation/facing,
hand attachments and gun poses outside the original spans. Default skins are used. Generic POV guns other than
the existing AK/Classic/Compact rigs have no reconstructed hands; separate magazine meshes are absent in the
source exports. Abilities and unknown equipment get no substitute gun. The environment is still the partial B Site.

Use the repo's launch.bat to open this package. Keep all app files together. Previous packages are preserved.
See PLAYER-VISIBILITY-PASS.md and final-verification/ for this package's current checks.

---

The following notes describe the previous Dolly package and its historical checks and limits.

"""
    (target / "START HERE.md").write_text(intro + (prior / "START HERE.md").read_text(encoding="utf-8"), encoding="utf-8")
    manifest = {"PriorPackage": prior.name, "PriorDllSha256": sha(prior / "app" / dll), "DllSha256": sha(target / "app" / dll),
                "SourcePass": str(work), "SourceCode": "development/dolly-20261018/desktop", "Files": []}
    for file in sorted((target / "app").rglob("*")):
        if file.is_file():
            manifest["Files"].append({"Path": file.relative_to(target).as_posix(), "Bytes": file.stat().st_size, "Sha256": sha(file)})
    manifest["BuildFileCount"] = len(manifest["Files"])
    (target / "BUILD-MANIFEST.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(target)
    print("DLL", manifest["DllSha256"], "files", manifest["BuildFileCount"])


if __name__ == "__main__":
    main()
