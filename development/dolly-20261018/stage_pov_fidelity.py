"""Pack finished private AgentAssetExport POV runs. Stdlib only; no archive/game access.

Usage: py -3.12 -B stage_pov_fidelity.py <task-root> [--output <new-dir>]
The default export/output directories are under animation-studio-pass-20261018.
Existing output files may only be reused when their bytes are identical.
"""
import argparse
from array import array
import hashlib
import json
import math
from pathlib import Path
import re
import struct
import sys


def load(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def sha(path):
    h = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def key(path):
    if not path:
        return None
    path = path.split(":")[0]
    path = path.rsplit(".", 1)[0] if "." in path.rsplit("/", 1)[-1] else path
    if path.startswith("/Game/"):
        path = "ShooterGame/Content/" + path[6:]
    return path


def bits(values):
    return "".join("1" if value else "0" for value in values)


def glb_document(path):
    data = Path(path).read_bytes()
    assert data[:4] == b"glTF" and struct.unpack_from("<I", data, 4)[0] == 2, path
    size = struct.unpack_from("<I", data, 12)[0]
    return json.loads(data[20:20 + size])


class Export:
    def __init__(self, root):
        self.root = Path(root)
        self.provenance_path = self.root / "provenance.json"
        self.provenance = load(self.provenance_path)
        assert self.provenance["ExitCode"] in (0, 1), self.provenance_path
        self.hashes = {row["Path"]: row["Sha256"] for row in self.provenance["Outputs"]}
        self.verified = set()
        self.job = load(self.root / "job.json")
        self.meshes = {}
        self.skeletons = {}
        passed_packages = {key(row["Path"]).lower() for row in self.provenance["Items"] if row.get("Passed")}
        for path in sorted((self.root / "info").rglob("*.json")):
            if path.name.endswith((".mesh-info.json", ".static-mesh-info.json", ".skeleton.json")):
                if path.name.endswith(".static-mesh-info.json"):
                    package = path.relative_to(self.root / "info").as_posix().removesuffix(".static-mesh-info.json")
                    if package.lower() not in passed_packages:
                        continue  # A failed metadata write may leave a truncated diagnostic file.
                self.verify(path)
                document = load(path)
                destination = self.skeletons if path.name.endswith(".skeleton.json") else self.meshes
                destination[key(document["SourcePackage"]).lower()] = (path, document)

    def verify(self, path):
        path = Path(path)
        relative = path.relative_to(self.root).as_posix()
        if relative not in self.verified:
            assert relative in self.hashes, "No export provenance for " + str(path)
            assert sha(path) == self.hashes[relative], "Changed source " + str(path)
            self.verified.add(relative)
        return path

    def exported(self, package, suffix):
        path = self.root / "export" / (key(package) + suffix)
        if not path.exists():
            matches = [p for p in (self.root / "export").rglob("*" + suffix)
                       if p.relative_to(self.root / "export").as_posix().lower() == (key(package) + suffix).lower()]
            assert len(matches) == 1, "Missing/ambiguous exported source " + str(path)
            path = matches[0]
        return self.verify(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("task_root", type=Path)
    for name in ("arms", "weapons", "clips", "bindings", "attachments", "attachments-retry", "layout", "output"):
        parser.add_argument("--" + name, type=Path)
    args = parser.parse_args()
    passdir = args.task_root / "animation-studio-pass-20261018"
    output = args.output or passdir / "source-pov"
    roots = {name: Export(getattr(args, name) or passdir / ("pov-export-" + name))
             for name in ("arms", "weapons", "clips")}
    attachment_root = args.attachments or passdir / "pov-export-attachments"
    if (attachment_root / "provenance.json").exists():
        roots["attachments"] = Export(attachment_root)
    finite_retry = passdir / "pov-export-attachments-finite-json"
    retry_root = args.attachments_retry or (finite_retry if (finite_retry / "provenance.json").exists()
                                           else passdir / "pov-export-attachments-retry")
    if (retry_root / "provenance.json").exists():
        roots["attachments_retry"] = Export(retry_root)
    layout_root = args.layout or passdir / "pov-export-layout"
    layout = {}
    if (layout_root / "provenance.json").exists():
        roots["layout"] = Export(layout_root)
        for path in (layout_root / "metadata").rglob("Gun--SCS_Node*.json"):
            roots["layout"].verify(path)
            props = load(path).get("Properties", {})
            variable = props.get("InternalVariableName")
            if variable in ("Magazine_1P", "SecondaryMagazine_1P"):
                component_path = path.with_name("Gun--" + variable + "_GEN_VARIABLE.json")
                roots["layout"].verify(component_path)
                component = load(component_path).get("Properties", {})
                layout[variable + "_GEN_VARIABLE"] = {"socket": props["AttachToName"], "source_socket": str(path),
                                                       "source_transform": str(component_path), "properties": component}
    bindings_path = args.bindings or passdir / "pov-export-jobs/native-state-bindings.json"
    bindings = load(bindings_path)["weapons"]
    output.mkdir(parents=True, exist_ok=True)
    source_files = {}

    def write_new(relative, data):
        destination = output / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        if destination.exists():
            assert destination.read_bytes() == data, "Refusing changed destination " + str(destination)
        else:
            with destination.open("xb") as stream:
                stream.write(data)
        return {"file": Path(relative).as_posix(), "sha256": hashlib.sha256(data).hexdigest()}

    def copy(export, source, relative):
        source = export.verify(source)
        descriptor = write_new(relative, source.read_bytes())
        descriptor["source"] = str(source)
        source_files[str(source)] = {"sha256": descriptor["sha256"], "export": str(export.root)}
        return descriptor

    def rig_record(export, package, relative):
        info_path, info = export.meshes[key(package).lower()]
        source = export.exported(package, ".glb")
        glb = glb_document(source)
        material_rows = []
        slots = info.get("MaterialSlots") or []
        for material in glb.get("materials", []):
            name = material.get("name", "")
            # Material order can differ from slot order. Revolver is a verified example.
            matches = [slot for slot in slots if slot.get("Material") and key(slot["Material"]).rsplit("/", 1)[-1] == name]
            if not matches:
                matches = [slot for slot in slots if slot.get("Slot") == name]
            assert matches and len({slot.get("Material") for slot in matches}) == 1, (package, name, matches)
            material_package = matches[0]["Material"]
            material_export = export
            try:
                material_path = export.exported(material_package, ".json")
            except AssertionError:
                material_export = roots["weapons"]
                material_path = material_export.exported(material_package, ".json")
            definition = load(material_path)
            textures = definition.get("Textures", {})
            diffuse = textures.get("Albedo") or textures.get("PM_Diffuse")
            if not diffuse:
                # Small emissive sights have no diffuse texture; keep their GLB material.
                assert any(token in name.lower() for token in ("tritium", "lambert", "holo")), (package, name, "no diffuse")
                continue
            texture = material_export.exported(diffuse, ".png")
            safe = re.sub(r"[^A-Za-z0-9_.-]", "_", name)
            texture_relative = str(Path(relative).with_suffix("")) + "-" + safe + ".png"
            properties = definition.get("Parameters", {}).get("Properties", {})
            overrides = properties.get("BasePropertyOverrides") or {}
            material_rows.append({"name": name, "base_color": copy(material_export, texture, texture_relative),
                                  "double_sided": bool(material.get("doubleSided", False) or overrides.get("TwoSided", False)
                                                       or overrides.get("bTwoSided", False)),
                                  "source_material": material_package, "source_material_json": str(material_path)})
            source_files[str(material_path)] = {"sha256": sha(material_path), "export": str(material_export.root)}
        return {"rig": copy(export, source, relative), "materials": material_rows,
                "source_package": key(package), "mesh_info": copy(export, info_path, str(Path(relative).with_suffix(".mesh-info.json"))),
                "skeleton": info.get("SkeletonPath")}

    manifest = {"schema": "mvm-pov-rigs-1", "agents": [], "weapons": [], "clips": [],
                "scope": "Private default S0 assets. Native CDO clip selection; animation phase and replay cosmetics remain inferred.",
                "units": "Animation: UE local centimetres, left-handed Z-up, quaternion X,Y,Z,W. Rigs: CUE4Parse glTF metres Y-up.",
                "bindings": write_new("native-state-bindings.json", bindings_path.read_bytes())}
    agent_labels = roots["arms"].job["labels"]["agents"]
    weapon_labels = roots["weapons"].job["labels"]["weapons"]
    for code, row in agent_labels.items():
        manifest["agents"].append(dict(code=code, **rig_record(roots["arms"], row["mesh"], "agents/" + code + ".glb")))
    for code, row in weapon_labels.items():
        record = dict(code=code, **rig_record(roots["weapons"], row["mesh"], "weapons/" + code + ".glb"))
        record["attachments"] = []
        # Gun-specific scope rigs are source matched. The C# assembler handles their socket transform.
        for package in row.get("attachments", []):
            leaf = key(package).rsplit("/", 1)[-1]
            socket = "Reflex" if "SniperScope" in leaf else "Magazine_Main"
            root_bone = "ScopeRoot" if "SniperScope" in leaf else "Magazine_Attachment"
            child = rig_record(roots["weapons"], package, "attachments/" + leaf + ".glb")
            record["attachments"].append(dict(socket=socket, root_bone=root_bone, **child))
        if "attachments" in roots:
            for component in roots["attachments"].job["labels"]["weapons"].get(code, []):
                if code == "MP5":
                    continue  # Its source skinned magazine is already staged above.
                attachment_export = next((roots[name] for name in ("attachments_retry", "attachments")
                                          if name in roots and key(component["path"]).lower() in roots[name].meshes), None)
                if attachment_export is None:
                    manifest.setdefault("unavailable_attachments", []).append(dict(weapon=code, **component))
                    continue
                leaf = key(component["path"]).rsplit("/", 1)[-1]
                source_layout = layout.get(component["component"])
                assert source_layout is not None, (code, component["component"], "native attachment layout unavailable")
                socket = source_layout["socket"]
                relative = source_layout["properties"]
                rotation = relative.get("RelativeRotation", {})
                pitch, yaw, roll = (math.radians(rotation.get(k, 0)) * .5 for k in ("Pitch", "Yaw", "Roll"))
                sp, cp, sy, cy, sr, cr = math.sin(pitch), math.cos(pitch), math.sin(yaw), math.cos(yaw), math.sin(roll), math.cos(roll)
                # UE FRotator::Quaternion, local X-roll/Y-pitch/Z-yaw signs.
                quaternion = [cr*sp*sy - sr*cp*cy, -cr*sp*cy - sr*cp*sy, cr*cp*sy - sr*sp*cy, cr*cp*cy + sr*sp*sy]
                child = rig_record(attachment_export, component["path"], "attachments/" + leaf + ".glb")
                record["attachments"].append(dict(socket=socket, component=component["component"],
                                                   source_component=component["source"], source_socket=source_layout["source_socket"],
                                                   source_transform=source_layout["source_transform"], socket_status="verified cooked Gun SCS node",
                                                   translation_ue_cm=[relative.get("RelativeLocation", {}).get(k, 0) for k in ("X", "Y", "Z")],
                                                   rotation_ue_quat=quaternion,
                                                   scale=[relative.get("RelativeScale3D", {}).get(k, 1) for k in ("X", "Y", "Z")],
                                                   **child))
        manifest["weapons"].append(record)

    clip_export = roots["clips"]
    clip_paths = {str(path.relative_to(clip_export.root / "anims").with_suffix("")).replace("\\", "/").lower(): path
                  for path in (clip_export.root / "anims").rglob("*.json")}
    skeletons = {}
    for export in roots.values():
        skeletons.update(export.skeletons)
    blob = bytearray(b"MVMPOV01" + struct.pack("<II", 1, 0))
    packed = {}

    def pack(package):
        package = key(package)
        normalized = package.lower()
        if normalized in packed:
            return packed[normalized]
        source = clip_paths.get(normalized)
        assert source is not None, "Required clip not exported: " + package
        clip_export.verify(source)
        document = load(source)
        assert key(document["SourcePath"]).lower() == normalized, source
        bones = document["Bones"]
        names = [bone["Name"] for bone in bones]
        frames = document["Frames"]
        count = document["NumFrames"]
        assert len(frames) == document["ExportedFrames"] == count and 1 <= count <= 8192, source
        assert len(set(names)) == len(names) and len(names) == document["SkeletonBones"], source
        keyed = [bone.get("SourceTrackPresent") is True for bone in bones]
        reliable = [True] * len(bones)
        floats = array("f")
        for frame_index, frame in enumerate(frames):
            assert frame["Frame"] == frame_index and len(frame["Tracks"]) == len(bones), source
            for index, transform in enumerate(frame["Tracks"]):
                assert transform["Name"] == names[index], source
                q = transform["RotationUEQuat"]
                t = transform["TranslationUECm"]
                s = transform["Scale3D"]
                values = q + t + s
                assert len(values) == 10 and all(math.isfinite(v) for v in values), source
                assert min(s) >= 0, (source, transform["Name"], "negative scale")
                qnorm = math.sqrt(sum(v * v for v in q))
                if qnorm < .5 or max(abs(v) for v in s) < 1e-6:
                    reliable[index] = False
                else:
                    assert abs(qnorm - 1) < .01, (source, transform["Name"], "nonunit quaternion")
                floats.extend(values)
        reference_key = key(document.get("RefPoseSeq")) if document.get("IsAdditive") else None
        reference = pack(reference_key) if reference_key else None
        if document.get("IsAdditive"):
            assert reference is not None, (source, "additive reference unavailable")
            assert reference["bones"] == names, source
            skeleton_pair = skeletons.get(key(document["SkeletonPath"]).lower())
            assert skeleton_pair is not None, (source, "skeleton unavailable for reliable mask")
            skeleton = skeleton_pair[1]
            bind = skeleton["Bones"]
            modes = skeleton.get("BoneTranslationRetargeting") or ["Animation"] * len(bind)
            assert [b["Name"] for b in bind] == names and len(modes) == len(names), source
            bad_rot, bad_t = [], []
            for index, bone in enumerate(bind):
                q = bone["RotationUEQuat"]
                norm = math.sqrt(sum(v * v for v in q))
                nonidentity = norm < .5 or math.degrees(2 * math.acos(min(1.0, abs(q[3]) / norm))) > 1e-3
                lost_translation = modes[index] == "Animation" and math.sqrt(sum(v * v for v in bone["TranslationUECm"])) > 1e-3
                bad_rot.append(reference["keyed"][index] == "0" and nonidentity)
                bad_t.append(reference["keyed"][index] == "0" and lost_translation)
            for index in range(len(names)):
                unreliable = bad_rot[index] or bad_t[index] or reference["reliable"][index] == "0"
                if document.get("AdditiveAnimType") == "AAT_RotationOffsetMeshSpace":
                    parent = bones[index]["ParentIndex"]
                    while parent >= 0:
                        unreliable = unreliable or bad_rot[parent]
                        parent = bones[parent]["ParentIndex"]
                reliable[index] = reliable[index] and not unreliable
        if sys.byteorder != "little":
            floats.byteswap()
        offset = len(blob)
        data = floats.tobytes()
        assert len(data) == count * len(names) * 40
        blob.extend(data)
        length = float(document["SequenceLength"])
        assert math.isfinite(length) and length > 0, source
        result = {"name": document["Name"], "byte_offset": offset, "frames": count,
                  "length": length, "rate": (count - 1) / length if count > 1 else 0.0,
                  "bones": names, "keyed": bits(keyed), "reliable": bits(reliable),
                  "additive": bool(document.get("IsAdditive")), "reference": reference["name"] if reference else None,
                  "reference_frame": int(document.get("RefFrameIndex") or 0),
                  "source_path": document["SourcePath"], "source_json": str(source), "source_sha256": sha(source),
                  "skeleton": document["SkeletonPath"], "additive_type": document.get("AdditiveAnimType"),
                  "_reference_key": reference_key}
        packed[normalized] = result
        source_files[str(source)] = {"sha256": result["source_sha256"], "export": str(clip_export.root)}
        return result

    aliases = set()

    def alias(package, code, target, state, slot=None, first_only=False):
        source = pack(package)
        identity = (code, target, state, source["name"], slot, first_only)
        if identity in aliases:
            return
        aliases.add(identity)
        record = {k: v for k, v in source.items() if not k.startswith("_")}
        record.update(weapon=code, target=target, state=state)
        if slot:
            record["slot"] = slot
        if first_only:
            record.update(name=source["name"] + "_Frame0", frames=1, length=0.0, rate=0.0,
                          additive=False, reference=None, reference_frame=0, fallback="source fire frame zero")
        manifest["clips"].append(record)
        if source["_reference_key"] and not first_only:
            alias(source["_reference_key"], code, target, "reference")

    for code, record in bindings.items():
        for state, package in record["preferred_arms_states"].items():
            alias(package, code, "arms", state)
        if code == "Melee" and "fire" not in record["preferred_arms_states"]:
            alias("ShooterGame/Content/Equippables/Melee/S0/1P/Anims/FP_Core_Melee_S0_Tactical_Attack1.uasset", code, "arms", "fire")
        for slot, package in record.get("movement_paths", {}).items():
            alias(package, code, "arms", "move", slot=slot)
        idle_add = record.get("character_slots", {}).get("IdleAdditiveAnimSlot1P", {}).get("path")
        if idle_add:
            alias(idle_add, code, "arms", "idle_loop")
        folder = key(weapon_labels[code]["mesh"]).rsplit("/Models/", 1)[0] + "/Anims/"
        own = [(name, path) for name, path in clip_paths.items() if name.startswith(folder.lower())]
        gun_candidates = {state: sorted(name for name, _ in own
                                       if re.search(r"/GN_Core_.*_" + token + r"$", name, re.I))
                          for state, token in [("idle", "IdlePose"), ("equip", "Equip"), ("fire", "Fire(?:Add)?"), ("reload", "Reload")]}
        for state, candidates in gun_candidates.items():
            if candidates:
                alias(candidates[0], code, "gun", state)
        if not gun_candidates["idle"]:
            if gun_candidates["fire"]:
                alias(gun_candidates["fire"][0], code, "gun", "idle", first_only=True)
            else:
                assert code == "Melee", (code, "gun idle/fire unavailable")
                # The default melee rig is rigid in first person; it follows R_WeaponPoint.
                _, mesh = roots["weapons"].meshes[key(weapon_labels[code]["mesh"]).lower()]
                offset = len(blob)
                for bone in mesh["Bones"]:
                    blob.extend(struct.pack("<10f", *(bone["RotationUEQuat"] + bone["TranslationUECm"] + bone["Scale3D"])))
                manifest["clips"].append({"name": "EQ_Melee_S0_BindPose", "target": "gun", "weapon": code, "state": "idle",
                                          "byte_offset": offset, "frames": 1, "length": 0.0, "rate": 0.0,
                                          "bones": [b["Name"] for b in mesh["Bones"]], "keyed": "1" * len(mesh["Bones"]),
                                          "reliable": "1" * len(mesh["Bones"]), "additive": False, "reference": None, "reference_frame": 0,
                                          "fallback": "source mesh reference pose"})
        for slot, row in record.get("gun_slots", {}).items():
            if row["path"].removesuffix(".uasset").lower() in clip_paths and any(token in slot for token in ("Run", "Walk")):
                alias(row["path"], code, "gun", "move", slot=slot)

    manifest["animation_binary"] = write_new("pov-animations.bin", bytes(blob))
    manifest["provenance"] = {name: {"file": str(export.provenance_path), "sha256": sha(export.provenance_path),
                                     "exit_code": export.provenance["ExitCode"]} for name, export in roots.items()}
    manifest["source_files"] = source_files
    # Byte offsets are absolute from file start; no runtime decoding or invented tracks.
    for row in manifest["clips"]:
        assert row["byte_offset"] >= 16 and row["byte_offset"] + row["frames"] * len(row["bones"]) * 40 <= len(blob), row["name"]
        assert len(row["bones"]) == len(row["keyed"]) == len(row["reliable"]), row["name"]
    write_new("pov-manifest.json", (json.dumps(manifest, indent=2) + "\n").encode("utf-8"))
    print(json.dumps({"output": str(output), "agents": len(manifest["agents"]), "weapons": len(manifest["weapons"]),
                      "clips": len(manifest["clips"]), "unique_sequences": len(packed), "animation_bytes": len(blob)}))


if __name__ == "__main__":
    main()
