"""mapkit lighting: the baked UE4 lighting of any VALORANT map in the app's SourceLightmaps / source-volume formats (stdlib only).

Stages (each resumable; finished products are kept and refused for overwrite):
    builtdata  MapBuiltData.exe under run-locked.ps1 -> <out>/builtdata/ (every level's MapBuildDataRegistry as JSON, the raw
               serialized mips of every BuiltData texture, the levels' light components)
    lightmaps  scene node -> (map, owner, component, instance) -> LOD0 MapBuildDataId -> MeshBuildData; the used DXT5 lightmap
               textures are repacked block for block into one atlas -> <out>/lighting/source-lightmaps/ (app format)
    volume     HighQualitySamples (SH3 RGB) of every level the scene includes -> <out>/lighting/source-volume/ (app format)
    lighting-verify   independent re-read of both products against the app loader's rules and the dumped sources
    lighting-compare  (validation map) regenerates both from a reference scene and compares with the app's existing data

The join, coefficient layout, atlas packing and volume layout reproduce lightmap-pass-20261017/build_lightmap_data.py and
volume-lighting-pass-20261017/build_volume_data.py (the Pearl passes the app ships); see README "Lighting".
Does not: decode, filter or re-encode texture blocks in the products (the verify preview PNG decodes colour endpoints only);
infer light that is not in the registries; render; change the app. Tool paths: MVM_MAP_BUILTDATA, MVM_ATLAS_CHECK, MVM_APP_BIN."""
import hashlib
import json
import math
import os
import struct
import time
from array import array
from pathlib import Path

from mk_common import HERE, TASK5, Stopped, is_game_refusal, log, move_aside, non_retryable_refusal, read_json, run_locked, run_native, sha256, valorant_named_processes, valorant_running, write_json

MAP_BUILTDATA = Path(os.environ.get('MVM_MAP_BUILTDATA', str(HERE / 'MapBuiltData' / 'bin' / 'Release' / 'net10.0' / 'MapBuiltData.exe')))
ATLAS_CHECK = Path(os.environ.get('MVM_ATLAS_CHECK', str(HERE / 'AtlasCheck' / 'bin' / 'Release' / 'net10.0' / 'AtlasCheck.exe')))
# the Studio build whose OpenTK/GLFW binaries AtlasCheck loads (the same ones the app uploads its atlas with)
APP_BIN = Path(os.environ.get('MVM_APP_BIN') or TASK5 / 'app')


def gpu_check(folder, report):
    """AtlasCheck under run-locked (GPU mutex): the app's upload calls on a hidden GL 4.6 context, every level read back and
    compared with the file. Returns its report, or None when AtlasCheck or the app binaries are absent."""
    if Path(report).exists():
        return read_json(report)
    if not ATLAS_CHECK.exists() or not APP_BIN.exists():
        return None
    run_locked(ATLAS_CHECK, [APP_BIN, folder, report], 15)
    return read_json(report) if Path(report).exists() else None


def builtdata(out, map_path):
    """Dumps every census level's BuiltData (and light components) once; returns the builtdata.json document."""
    out = Path(out)
    target = out / 'builtdata'
    if (target / 'builtdata.json').exists():
        doc = read_json(target / 'builtdata.json')
        if doc.get('Map') != map_path:
            raise SystemExit(f'{target} belongs to {doc.get("Map")}, not {map_path}')
        log('builtdata exists:', doc['Counts'])
        return doc
    if target.exists():
        n = 1
        while (out / f'builtdata.incomplete-{n}').exists():
            n += 1
        target.rename(out / f'builtdata.incomplete-{n}')
    if not MAP_BUILTDATA.exists():
        raise SystemExit(f'MapBuiltData.exe missing: build it with {HERE / "MapBuiltData" / "build.ps1"}')
    census = read_json(out / 'census' / 'census.json')
    if census.get('Map') != map_path:
        raise SystemExit('census belongs to another map')
    levels = [l['Package'] for l in census['Levels'] if not l.get('Error')]
    request = out / 'builtdata-levels.json'
    if request.exists():
        if read_json(request)['levels'] != levels:
            raise SystemExit(f'{request} lists other levels than the census; move it aside')
    else:
        write_json(request, dict(schema='mapkit-builtdata-levels/1', map=map_path, levels=levels))
    fatal_refusal = None
    for attempt in range(4):
        # run_locked queues on the machine-wide mutex the Studio checks also hold, so normally no app runs once it starts. The
        # tool still refuses any *VALORANT* process (e.g. an app started outside the mutex): then wait for it and retry.
        code, lines = run_native(MAP_BUILTDATA, [request, target], 30)
        fatal_refusal = non_retryable_refusal(code, lines)
        if fatal_refusal is not None:
            break
        if not is_game_refusal(code, lines) or valorant_running():
            break
        if target.exists() and not (target / 'builtdata.json').exists():
            target.rename(out / f'builtdata.refused-{attempt + 1}-{int(time.time())}')
        waited = 0
        while valorant_named_processes() and not valorant_running() and waited < 1800:
            time.sleep(30)
            waited += 30
        log(f'refused by a non-game VALORANT* process; waited {waited} s, retrying')
    n = 1
    while (out / f'builtdata-run-{n}.log').exists():
        n += 1
    (out / f'builtdata-run-{n}.log').write_text('\n'.join(lines), encoding='utf-8')
    if fatal_refusal is not None:
        raise SystemExit(f'builtdata failed (exit {code}): {fatal_refusal}; see {out / f"builtdata-run-{n}.log"}')
    if is_game_refusal(code, lines) and valorant_running():
        raise Stopped('VALORANT is running. Close the game first.')
    if not (target / 'builtdata.json').exists():
        raise SystemExit(f'builtdata failed (exit {code}); see {out / f"builtdata-run-{n}.log"}')
    doc = read_json(target / 'builtdata.json')
    log(f'builtdata exit {code}:', doc['Counts'])
    return doc


# ---------------------------------------------------------------------------------------------------------------- sources
def texture_key(object_name):
    """"LightMapTexture2D'Rook_Art_Mid_BuiltData:HQ_Lightmap0_35'" -> 'Rook_Art_Mid_BuiltData:HQ_Lightmap0_35'."""
    return object_name[object_name.index("'") + 1:-1]


class Sources:
    """The dumped BuiltData of one map: MeshBuildData by MapBuildDataId, texture inventory, registries by level."""

    def __init__(self, out, *, legacy_guid_fallback=False):
        self.folder = Path(out) / 'builtdata'
        self.doc = read_json(self.folder / 'builtdata.json')
        if self.doc.get('ExitCode') not in (0, 1) or self.doc['Archives'].get('Refused') or self.doc['Archives'].get('Fatal'):
            raise SystemExit('builtdata dump did not complete; rerun the builtdata stage')
        self.legacy_guid_fallback = legacy_guid_fallback
        self.mesh = {}          # id -> MeshBuildData entry (legacy comparison only)
        self.level_mesh = {}    # level package -> {id -> MeshBuildData}: UE resolves a component through its own level's registry
        self.scenario = None    # the included lighting-scenario level: while one is loaded UE takes the light data of every level from its registry
        self.duplicates = []    # ids whose entries differ between registries (resolved per level; never through the union)
        self.textures = {}      # 'Pkg_BuiltData:Export' -> texture row (+ 'Level')
        self.registries = {}    # level package -> registry JSON path
        for lv in self.doc['Levels']:
            reg = lv.get('Registry')
            stem = lv['BuiltData'].rsplit('/', 1)[-1][:-len('.uasset')]
            for t in lv.get('Textures') or []:
                self.textures[f"{stem}:{t['Export']}"] = dict(t, Level=lv['Level'])
            if not reg:
                continue
            self.registries[lv['Level']] = self.folder / reg['Written']['File']
            own = self.level_mesh[lv['Level']] = self.registry(lv['Level']).get('MeshBuildData') or {}
            if legacy_guid_fallback:
                for k, v in own.items():
                    if k in self.mesh and self.mesh[k] != v and k not in self.duplicates:
                        self.duplicates.append(k)
                    self.mesh[k] = v

        plan = Path(out) / 'plan' / 'levels.json'
        scenarios = [l['package'] for l in (read_json(plan) if plan.exists() else []) if l.get('include') and l.get('lighting_scenario') and l['package'] in self.registries]
        if len(scenarios) > 1:
            raise SystemExit('more than one lighting scenario would be loaded: ' + ', '.join(scenarios))
        self.scenario = scenarios[0] if scenarios else None

    def lookup(self, level, mesh_build_data_id):
        """(entry, how): bind by owning level and GUID, or by the loaded lighting scenario. Legacy comparison may use the old GUID-only union."""
        if self.scenario:
            entry = self.level_mesh[self.scenario].get(mesh_build_data_id)
            return entry, 'lighting scenario registry' if entry else 'not in the lighting scenario registry'
        own = self.level_mesh.get(level)
        if own is not None and mesh_build_data_id in own:
            return own[mesh_build_data_id], 'own level registry'
        if not self.legacy_guid_fallback:
            return None, 'own level registry unavailable' if own is None else 'not in own level registry'
        if mesh_build_data_id in self.duplicates:
            return None, 'id collides across other levels'
        if mesh_build_data_id in self.mesh:
            return self.mesh[mesh_build_data_id], 'another level registry'
        return None, 'not in any registry'

    def registry(self, level):
        return read_json(self.registries[level])

    def mip_path(self, key, m):
        rows = [x for x in self.textures[key]['Mips'] if x['Mip'] == m]
        return self.folder / rows[0]['Written']['File']


def scene_doc(glb):
    with open(glb, 'rb') as f:
        head = f.read(20)
        if struct.unpack_from('<I', head, 0)[0] != 0x46546C67:
            raise SystemExit(f'{glb} is not a GLB')
        return json.loads(f.read(struct.unpack_from('<I', head, 12)[0]))


def primitive_vertex_counts(doc):
    """(mesh, primitive) -> POSITION count: the app checks every leaf's source vertex index against the UV range count."""
    return {(mi, pi): doc['accessors'][p['attributes']['POSITION']]['count'] for mi, m in enumerate(doc['meshes']) for pi, p in enumerate(m['primitives'])}


def census_components(census):
    """(level basename, owner, component) -> census component (the key the scene extras and the Pearl join use)."""
    rows = {}
    for c in census['Components']:
        if c.get('Error'):
            continue
        rows.setdefault((c['Level'].rsplit('/', 1)[-1], c['Owner'], c['Component']), c)
    return rows


def join_rows_from_extras(doc, census):
    """Join rows for a scene whose nodes carry mvmSource* extras (the Pearl app scene): node order, census components."""
    comps = census_components(census)
    meshes = census['Meshes']
    rows = []
    for ni, nd in enumerate(doc['nodes']):
        e = nd.get('extras') or {}
        if 'mvmSourceMap' not in e or 'mesh' not in nd:
            continue
        c = comps.get((e['mvmSourceMap'].rsplit('/', 1)[-1], e['mvmSourceOwner'], e['mvmSourceComponent']))
        mesh = meshes.get(c['Mesh']) if c and c.get('Mesh') else None
        rows.append(dict(node=ni, mesh=nd['mesh'], instance=e.get('mvmInstanceIndex'), level=c['Level'] if c else None,
                         ids=(c or {}).get('MapBuildDataIds') or [], instance_count=(c or {}).get('InstanceCount'),
                         mesh_package=(c or {}).get('Mesh'), coord=None if not mesh or mesh.get('Error') else mesh.get('LightMapCoordinateIndex')))
    return rows


def join_rows_from_evidence(doc, evidence, census):
    """Join rows for a mapkit scene from its evidence (map_build_data_ids, lightmap_coordinate_index per placement)."""
    comps = census_components(census)
    rows = []
    for p in evidence['placements']:
        c = comps.get((p['map_package'].rsplit('/', 1)[-1], p['owner'], p['component']))
        nd = doc['nodes'][p['node']]
        if (nd.get('extras') or {}).get('mvmSourceComponent') != p['component'] or 'mesh' not in nd:
            raise SystemExit(f'scene node {p["node"]} does not match its evidence row')
        if c is not None and (c.get('MapBuildDataIds') or []) != (p.get('map_build_data_ids') or []):
            raise SystemExit(f'scene node {p["node"]}: evidence MapBuildDataIds differ from the census')
        rows.append(dict(node=p['node'], mesh=nd['mesh'], instance=p['instance_index'], level=p['map_package'], ids=p.get('map_build_data_ids') or [],
                         instance_count=(c or {}).get('InstanceCount'), mesh_package=p['mesh'], coord=p.get('lightmap_coordinate_index')))
    return rows


# ---------------------------------------------------------------------------------------------------------------- lightmaps
def bind_nodes(rows, src):
    """Node -> lightmap binding, as lightmap-pass-20261017/build_lightmap_data.py: LOD0 MapBuildDataId -> MeshBuildData.LightMap;
    an ISM/HISM instance takes its PerInstanceLightmapData bias in place of the component bias. Returns (node_rows, mesh_coord,
    coefs, stats, reasons) with coefficient rows in first-use order."""
    stats, reasons = {}, {}

    def count(k, node=None):
        stats[k] = stats.get(k, 0) + 1
        if node is not None:
            reasons.setdefault(k, []).append(node)
    node_rows, mesh_coord, coef_index, coefs = {}, {}, {}, []
    for r in rows:
        if not r['ids'] or r['coord'] is None:
            count('no component/mesh data', r['node'])
            continue
        entry, how = src.lookup(r['level'], r['ids'][0])
        count('MeshBuildData via ' + how)
        lm = (entry or {}).get('LightMap')
        if not lm or not lm['Textures'][0]:
            count('no lightmap', r['node'])
            continue
        tex = texture_key(lm['Textures'][0]['ObjectName'])
        if tex not in src.textures:
            count('texture not dumped', r['node'])
            continue
        per = entry.get('PerInstanceLightmapData') or []
        sx, sy = lm['CoordinateScale']['X'], lm['CoordinateScale']['Y']
        bx, by = lm['CoordinateBias']['X'], lm['CoordinateBias']['Y']
        if r['instance_count'] is not None:
            if len(per) != r['instance_count']:
                count('instance count mismatch', r['node'])
                continue
            b = per[r['instance']]['LightmapUVBias']
            count('instanced (component bias %s)' % ('zero' if bx == 0 and by == 0 else 'nonzero'))
            bx, by = b['X'], b['Y']
        prev = mesh_coord.setdefault(r['mesh'], (r['mesh_package'], r['coord']))
        if prev != (r['mesh_package'], r['coord']):
            count('mesh shared by different packages', r['node'])
            continue
        cid = r['ids'][0]
        coefficients = [lm[field][band][channel] for field in ('ScaleVectors', 'AddVectors')
                        for band in range(2) for channel in 'XYZW']
        # A GUID can occur in different owning registries with different baked coefficients.
        key = (cid, tuple(coefficients))
        if key not in coef_index:
            coef_index[key] = len(coefs)
            coefs.append(coefficients)
        node_rows[r['node']] = dict(c=coef_index[key], t=tex, s=[sx, sy], b=[bx, by], id=cid, level=r['level'], mesh=r['mesh'])
    return node_rows, mesh_coord, coefs, stats, reasons


def select_uv(mesh_coord, node_rows, layout, uv_floats, vertex_counts, stats):
    """Lightmap UV ranges for the meshes the bound nodes use, from a Uv+Meshes layout (mapkit sidecar or an app folder),
    re-concatenated in mesh order. Drops nodes whose mesh has no UV range (as the Pearl pass) and refuses a range whose
    vertex count differs from the scene primitive (the app throws on a leaf whose source index exceeds its range)."""
    chunks, meshes, floats, shared = [], {}, 0, {}
    for mi, _ in sorted(mesh_coord.items()):
        rows = []
        for pi, offset, n in layout.get(str(mi), []):
            if vertex_counts.get((mi, pi)) != n:
                stats['uv range vertex count differs from scene primitive'] = stats.get('uv range vertex count differs from scene primitive', 0) + 1
                continue
            if (offset, n) in shared:  # a range the layout shares between meshes (material variants of one source mesh) is written once
                rows.append([pi, shared[(offset, n)], n])
                continue
            part = uv_floats[offset:offset + 2 * n]
            if len(part) != 2 * n or not all(math.isfinite(x) for x in part):
                raise SystemExit(f'lightmap UV range of mesh {mi} primitive {pi} is invalid')
            chunks.append(part.tobytes())
            shared[(offset, n)] = floats
            rows.append([pi, floats, n])
            floats += 2 * n
        if rows:
            meshes[mi] = rows
    for ni in [n for n, r in node_rows.items() if r['mesh'] not in meshes]:
        del node_rows[ni]
        stats['node without uv'] = stats.get('node without uv', 0) + 1
    return b''.join(chunks), floats, meshes


def pack_atlas(sizes, used, width, max_height):
    """Buddy-packs square power-of-two tiles (largest first) into CELL-sized cells of a width-wide atlas, as the Pearl pass.
    The height is the smallest multiple of CELL that holds the tile area (CELL = 2048, or the largest tile). Buddy packing of
    power-of-two squares sorted largest first leaves no holes, so the area bound is exact."""
    cell = max([2048] + [sizes[t] for t in used])
    if width % cell or cell > width:
        raise SystemExit(f'atlas width {width} is not a multiple of the cell {cell}')
    area = sum(max(sizes[t], 8) ** 2 for t in used)
    rows_needed = -(-area // (cell * cell) // (width // cell))
    height = rows_needed * cell
    if height > max_height:
        return None, height, cell
    free = {cell: [(x, y) for y in range(0, height, cell) for x in range(0, width, cell)]}
    place = {}

    def take(size):
        if free.get(size):
            return free[size].pop(0)
        if size >= cell:
            raise SystemExit('atlas full')
        x, y = take(size * 2)
        free.setdefault(size, []).extend([(x + size, y), (x, y + size), (x + size, y + size)])
        return (x, y)
    for t in used:
        place[t] = take(max(sizes[t], 8))
    return place, height, cell


def atlas_levels(src, used, place, width, height, levels, demote=None):
    """Copies each texture's raw DXT5 blocks per mip into the atlas levels (nothing decoded or re-encoded). A tile smaller
    than one block at a level takes its 4x4 mip at the tile's block, as the Pearl pass. A texture demoted by d starts at its
    mip d (budget fallback; d = 0 for every texture that fits)."""
    demote = demote or {}
    out = []
    for level in range(levels):
        w, h = width >> level, height >> level
        bw, bh = max(w // 4, 1), max(h // 4, 1)
        buf = bytearray(bw * bh * 16)
        for t in used:
            size = src.textures[t]['SizeX']
            x, y = place[t]
            m = level + demote.get(t, 0)
            while (size >> m) < 4:
                m -= 1
            data = src.mip_path(t, m).read_bytes()
            n = max((size >> m) // 4, 1)
            if len(data) != n * n * 16:
                raise SystemExit(f'{t} mip {m}: {len(data)} bytes, expected {n * n * 16}')
            by0, bx0 = (y >> level) // 4, (x >> level) // 4
            for r in range(n):
                at = ((by0 + r) * bw + bx0) * 16
                buf[at:at + n * 16] = data[r * n * 16:(r + 1) * n * 16]
        out.append(bytes(buf))
    return out


def check_textures(src, used, levels, demote=None):
    demote = demote or {}
    refused = {}
    for t in used:
        tx = src.textures[t]
        s = tx['SizeX']
        mips = {m['Mip'] for m in tx['Mips']}
        why = None
        if tx['PixelFormat'] != 'PF_DXT5':
            why = 'pixel format ' + str(tx['PixelFormat'])
        elif tx['SizeX'] != tx['SizeY']:
            why = 'non-square'
        elif s & (s - 1) or s < 4:
            why = 'not a power of two'
        elif not all(k in mips for k in range(demote.get(t, 0), demote.get(t, 0) + levels) if (s >> k) >= 4) or not any((s >> k) == 4 for k in mips):
            why = 'missing mips'
        if why:
            refused[t] = why
    return refused


def build_lightmaps(target, code, scene_glb, rows, src, layout_json, layout_bin, atlas_max=16384, levels=6):
    """Writes target/{lightmap-atlas.bin, lightmap-uv.bin, lightmap-bindings.json} in the app's SourceLightmaps format and
    returns the evidence dict. Refuses an existing target."""
    target = Path(target)
    if target.exists():
        raise SystemExit(f'{target} exists; refusing to overwrite')
    scene_sha = sha256(scene_glb)
    doc = scene_doc(scene_glb)
    node_rows, mesh_coord, coefs, stats, reasons = bind_nodes(rows, src)
    uv_all = array('f')
    uv_all.frombytes(Path(layout_bin).read_bytes())
    uv, uv_floats, meshes = select_uv(mesh_coord, node_rows, layout_json['Meshes'], uv_all, primitive_vertex_counts(doc), stats)
    used = sorted({r['t'] for r in node_rows.values()}, key=lambda t: (-src.textures[t]['SizeX'], t))
    refused = check_textures(src, used, levels)
    if refused:
        # Not met on Pearl or Corrode (every used lightmap is a square power-of-two DXT5 with a full mip chain). A map that
        # needs it must first extend the tile rule (fold a non-square texture into the node scale/bias).
        raise SystemExit(f'unsupported lightmap textures: {refused}')
    width = atlas_max
    # Budget: the atlas is at most atlas_max x atlas_max (the app loader takes 16384). Over it, the largest texture (then by
    # name) is demoted to its next mip, one step at a time, down to 128 px: raw blocks of a smaller mip, never re-encoded;
    # node scale/bias are normalized texture coordinates and stay valid. Every demotion is recorded in the evidence.
    demote, needed = {}, None
    while True:
        sizes = {t: src.textures[t]['SizeX'] >> demote.get(t, 0) for t in used}
        used = sorted(used, key=lambda t: (-sizes[t], t))
        place, height, cell = pack_atlas(sizes, used, width, atlas_max)
        needed = needed or height
        if place is not None:
            break
        candidates = [t for t in used if sizes[t] > 128]
        if not candidates:
            raise SystemExit(f'lightmap tiles need a {width}x{needed} atlas even at 128 px; over the {atlas_max} budget')
        demote[candidates[0]] = demote.get(candidates[0], 0) + 1
    refused = check_textures(src, used, levels, demote)
    if refused:
        raise SystemExit(f'demoted lightmap textures lack mips: {refused}')
    lv = atlas_levels(src, used, place, width, height, levels, demote)
    atlas = b''.join(lv)
    offsets, at = [], 0
    for b in lv:
        offsets.append(at)
        at += len(b)
    target.mkdir(parents=True)
    (target / 'lightmap-atlas.bin').write_bytes(atlas)
    (target / 'lightmap-uv.bin').write_bytes(uv)
    tiles = {t: [place[t][0], place[t][1], sizes[t]] for t in used}
    mip_sha = lambda t, k: [m for m in src.textures[t]['Mips'] if m['Mip'] == k][0]['Written']['Sha256']
    binding = dict(Note=f'Recovered UE4 HQ lightmaps (static {code} lighting). Raw DXT5 blocks repacked into one atlas; nothing re-encoded. Node transforms/UVs are source data; the shading formula follows UE4 HQ lightmap decode.',
                   SceneSha256=scene_sha, Atlas=dict(File='lightmap-atlas.bin', Sha256=hashlib.sha256(atlas).hexdigest(), Width=width, Height=height, Levels=levels,
                                                     LevelOffsets=offsets, LevelBytes=[len(b) for b in lv]),
                   Uv=dict(File='lightmap-uv.bin', Sha256=hashlib.sha256(uv).hexdigest(), Floats=uv_floats),
                   Textures={t: dict(Tile=tiles[t], SourceSha256Mip0=mip_sha(t, demote.get(t, 0))) for t in used},
                   Coefficients=coefs, Meshes={str(k): v for k, v in meshes.items()},
                   Nodes={str(k): [r['c'], *tiles[r['t']], *r['s'], *r['b']] for k, r in sorted(node_rows.items())})
    (target / 'lightmap-bindings.json').write_text(json.dumps(binding, separators=(',', ':')))
    per_level, size_hist = {}, {}
    for r in node_rows.values():
        per_level[r['level']] = per_level.get(r['level'], 0) + 1
    for t in used:
        size_hist[src.textures[t]['SizeX']] = size_hist.get(src.textures[t]['SizeX'], 0) + 1
    tile_area = sum(s[2] ** 2 for s in tiles.values())
    return dict(scene_glb=str(scene_glb), scene_sha256=scene_sha, join_rows=len(rows), nodes=len(node_rows), meshes=len(meshes), coefficients=len(coefs),
                textures=len(used), texture_sizes={str(k): v for k, v in sorted(size_hist.items())}, stats=stats,
                unbound_examples={k: v[:20] for k, v in reasons.items()}, bound_by_level=dict(sorted(per_level.items(), key=lambda x: str(x[0]))),
                demoted={t: dict(steps=d, source_size=src.textures[t]['SizeX'], tile_size=sizes[t]) for t, d in demote.items()}, atlas_height_needed_without_demotion=needed,
                atlas=dict(width=width, height=height, cell=cell, levels=levels, bytes=len(atlas), level0_bytes=len(lv[0]),
                           tile_area_pixels=tile_area, fill=tile_area / (width * height)),
                uv=dict(floats=uv_floats, bytes=len(uv)), files={f.name: dict(bytes=f.stat().st_size, sha256=sha256(f)) for f in sorted(target.iterdir())})


def lightmaps(out, map_path, atlas_max=16384):
    """The lightmaps stage for a mapkit scene (<out>/scene/<code>-world.glb with its lightmap-UV sidecar and evidence)."""
    out = Path(out)
    code = map_path.rstrip('/').split('/')[-1]
    product = out / 'lighting' / 'source-lightmaps'
    evidence_path = out / 'lighting' / 'lightmap-evidence.json'
    if (product / 'lightmap-bindings.json').exists() and evidence_path.exists():
        log('lightmaps exist:', read_json(evidence_path)['summary'])
        return
    if product.exists():
        n = 1
        while (out / 'lighting' / f'source-lightmaps.incomplete-{n}').exists():
            n += 1
        product.rename(out / 'lighting' / f'source-lightmaps.incomplete-{n}')
    scene = out / 'scene' / f'{code.lower()}-world.glb'
    layout_json = read_json(out / 'scene' / f'{code.lower()}-world.lightmap-uv.json')
    if layout_json['SceneSha256'] != sha256(scene):
        raise SystemExit('lightmap-UV sidecar belongs to another scene')
    layout_bin = out / 'scene' / layout_json['Uv']['File']
    if sha256(layout_bin) != layout_json['Uv']['Sha256']:
        raise SystemExit('lightmap-UV sidecar bin changed')
    evidence = read_json(out / 'scene' / f'{code.lower()}-world.evidence.json')
    census = read_json(out / 'census' / 'census.json')
    src = Sources(out)
    rows = join_rows_from_evidence(scene_doc(scene), evidence, census)
    ev = build_lightmaps(product, code, scene, rows, src, layout_json, layout_bin, atlas_max)
    summary = dict(nodes=ev['nodes'], of=len(rows), textures=ev['textures'], atlas=f"{ev['atlas']['width']}x{ev['atlas']['height']}",
                   atlas_mib=round(ev['atlas']['bytes'] / 2 ** 20, 1), coefficients=ev['coefficients'], stats=ev['stats'])
    write_json(evidence_path, dict(schema='mapkit-lightmaps/1', map=map_path, summary=summary, budget=dict(
        atlas_max_edge=atlas_max, app_loader_max_edge=16384, gpu_bytes_dxt5_with_mips=ev['atlas']['bytes'],
        app_peak_ram_bytes_estimate=2 * ev['atlas']['bytes'],
        note='The app reads the atlas file whole (File.ReadAllBytes) and copies each level into its own array before upload, so peak managed memory is about twice the file; the GPU holds one DXT5 copy with mips.'),
        sources=dict(builtdata=str(src.folder / 'builtdata.json'), builtdata_sha256=sha256(src.folder / 'builtdata.json'), uv_sidecar=layout_json['Uv']['Sha256']), **ev))
    log('lightmaps:', summary)


# ---------------------------------------------------------------------------------------------------------------- volume
FLOATS_PER_SAMPLE = 31  # x, y, z (UE cm), radius, SH3 R0..8, G0..8, B0..8 (FSHVectorRGB3 incident lighting), float32


def volume_rows(registry):
    """HighQualitySamples of one MapBuildDataRegistry as 31-float rows, as volume-lighting-pass-20261017/build_volume_data.py."""
    rows = []
    for v in (registry.get('LevelPrecomputedLightVolumeBuildData') or {}).values():
        if v.get('NumSHSamples') != 9:
            raise SystemExit(f'volume NumSHSamples {v.get("NumSHSamples")} (expected 9: SH3)')
        for s in v.get('HighQualitySamples', []):
            p, sh = s['Position'], s['Lighting']
            if len(sh) != 3 or any(len(c) != 9 for c in sh):
                raise SystemExit('volume sample is not SH3 RGB')
            rows.append([p['X'], p['Y'], p['Z'], s['Radius']] + sh[0] + sh[1] + sh[2])
    return rows


def pack_rows(rows):
    return b''.join(struct.pack('<31f', *r) for r in rows)


def bounds_of(rows):
    if not rows:
        return None
    return [[min(r[i] for r in rows) for i in range(3)], [max(r[i] for r in rows) for i in range(3)]]


def volume(out, map_path):
    """HQ volume samples of every level the scene includes (plan include=True: persistent, art, lighting), in census order.
    Samples of other levels are listed in the manifest, not included."""
    out = Path(out)
    target = out / 'lighting' / 'source-volume'
    if (target / 'volume-manifest.json').exists():
        log('volume exists:', read_json(target / 'volume-manifest.json')['Samples'])
        return
    if target.exists():
        log('preserved incomplete volume output in', move_aside(target).name)
    src = Sources(out)
    plan = {l['package']: l for l in read_json(out / 'plan' / 'levels.json')}
    rows, levels, excluded = [], {}, {}
    for lv in src.doc['Levels']:
        if lv['Level'] not in src.registries:
            continue
        name = lv['BuiltData'].rsplit('/', 1)[-1][:-len('.uasset')]
        r = volume_rows(src.registry(lv['Level']))
        p = plan.get(lv['Level'], {})
        if p.get('include'):
            rows += r
            levels[name] = len(r)
        elif r:
            excluded[name] = dict(samples=len(r), streaming_class=p.get('streaming_class'), level_class=p.get('cls'), bounds_ue_cm=bounds_of(r))
    data = pack_rows(rows)
    target.mkdir(parents=True)
    (target / 'volume-samples.bin').write_bytes(data)
    m = dict(Note=f'UE4 precomputed light volume HighQualitySamples (FSHVectorRGB3 incident lighting) from the {map_path.rsplit("/", 1)[-1]} BuiltData registries. Static sun and sky are included.',
             Samples=len(rows), FloatsPerSample=FLOATS_PER_SAMPLE, Sha256=hashlib.sha256(data).hexdigest(), Levels=levels,
             LevelRule='levels the scene includes (mapkit plan include=True: persistent, art, lighting), census order',
             ExcludedLevelsWithSamples=excluded, BoundsUECm=bounds_of(rows), Map=map_path, Builtdata=str(src.folder / 'builtdata.json'))
    write_json(target / 'volume-manifest.json', m)
    log('volume:', len(rows), 'samples from', len(levels), 'levels;', sum(e['samples'] for e in excluded.values()), 'excluded')


# ---------------------------------------------------------------------------------------------------------------- verify
def dxt5_png(level_bytes, width, height, path):
    """Decodes one DXT5 atlas level's colour endpoints/indices to an 8-bit RGB PNG (a visual check of the raw blocks only:
    the lightmap encoding itself is not decoded, so this is not a lighting image)."""
    import zlib
    bw, bh = width // 4, height // 4
    rows = [bytearray(width * 3) for _ in range(height)]
    for by in range(bh):
        for bx in range(bw):
            b = level_bytes[(by * bw + bx) * 16:(by * bw + bx) * 16 + 16]
            c0, c1, bits = struct.unpack_from('<HHI', b, 8)
            e = [((c >> 11) * 255 // 31, ((c >> 5) & 63) * 255 // 63, (c & 31) * 255 // 31) for c in (c0, c1)]
            pal = [e[0], e[1], tuple((2 * a + b2) // 3 for a, b2 in zip(*e)), tuple((a + 2 * b2) // 3 for a, b2 in zip(*e))]
            for i in range(16):
                px = pal[(bits >> (2 * i)) & 3]
                y, x = by * 4 + i // 4, bx * 4 + i % 4
                rows[y][x * 3:x * 3 + 3] = bytes(px)
    raw = b''.join(b'\x00' + bytes(r) for r in rows)
    chunk = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    Path(path).write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 6)) + chunk(b'IEND', b''))


def check_tiles(b, levels, src, add):
    """Tiles inside the atlas, non-overlapping, and at every level whose tile is >= 4 px byte-identical to the source mip of
    that size (the top mip is mip 0 unless the budget demoted the texture)."""
    w = b['Atlas']['Width']
    tiles = {t: v['Tile'] for t, v in b['Textures'].items()}
    rects = sorted((x, y, s, t) for t, (x, y, s) in tiles.items())
    overlap = [(r1[3], r2[3]) for i, r1 in enumerate(rects) for r2 in rects[i + 1:i + 40] if r1[0] < r2[0] + max(r2[2], 8) and r2[0] < r1[0] + max(r1[2], 8) and r1[1] < r2[1] + max(r2[2], 8) and r2[1] < r1[1] + max(r1[2], 8)]
    outside = [t for t, (x, y, s) in tiles.items() if x < 0 or y < 0 or x + max(s, 8) > w or y + max(s, 8) > b['Atlas']['Height']]
    add('tiles inside the atlas and not overlapping', not overlap and not outside, dict(overlap=overlap[:5], outside=outside[:5]))
    blocks_ok, blocks_checked, mismatched = 0, 0, []
    for t, (x, y, s) in tiles.items():
        tx = src.textures.get(t)
        if tx is None:
            mismatched.append((t, 'not in dump'))
            continue
        base = [m['Mip'] for m in tx['Mips'] if (tx['SizeX'] >> m['Mip']) == s]  # the tile's top mip (0 unless demoted)
        if not base or [m for m in tx['Mips'] if m['Mip'] == base[0]][0]['Written']['Sha256'] != b['Textures'][t]['SourceSha256Mip0']:
            mismatched.append((t, 'top mip sha'))
            continue
        for level in range(b['Atlas']['Levels']):
            if (s >> level) < 4:
                continue
            n = (s >> level) // 4
            bw = (w >> level) // 4
            view = memoryview(levels[level])
            got = b''.join(view[(((y >> level) // 4 + r) * bw + (x >> level) // 4) * 16:(((y >> level) // 4 + r) * bw + (x >> level) // 4) * 16 + n * 16] for r in range(n))
            blocks_checked += 1
            if hashlib.sha256(got).hexdigest() == [m for m in tx['Mips'] if m['Mip'] == base[0] + level][0]['Written']['Sha256']:
                blocks_ok += 1
            else:
                mismatched.append((t, level))
    add('every tile at every level whose tile is >= 4 px equals the source mip byte for byte', not mismatched and blocks_ok == blocks_checked, dict(checked=blocks_checked, mismatched=mismatched[:10]))


def check_app_format(folder, scene_sha, checks):
    """The SourceLightmaps.Load rules (desktop/SourceLightmaps.cs), re-implemented: returns the parsed bindings."""
    folder = Path(folder)
    b = json.loads((folder / 'lightmap-bindings.json').read_text())
    add = lambda name, ok, detail=None: checks.append(dict(check=name, passed=bool(ok), detail=detail))
    add('bindings SceneSha256 equals the scene GLB', b['SceneSha256'] == scene_sha, b['SceneSha256'])
    a, u = b['Atlas'], b['Uv']
    add('atlas file SHA-256 equals Atlas.Sha256', sha256(folder / a['File']) == a['Sha256'])
    add('UV file SHA-256 equals Uv.Sha256', sha256(folder / u['File']) == u['Sha256'])
    w, h, L = a['Width'], a['Height'], a['Levels']
    add('atlas 4..16384 px per edge and 1..8 levels (app loader)', 4 <= w <= 16384 and 4 <= h <= 16384 and 1 <= L <= 8, [w, h, L])
    expected = [max(1, (w >> l) // 4) * max(1, (h >> l) // 4) * 16 for l in range(L)]
    raw_size = (folder / a['File']).stat().st_size
    add('every level holds exactly its DXT5 block count (app loader)', a['LevelBytes'] == expected and all(a['LevelOffsets'][l] + expected[l] <= raw_size for l in range(L)), a['LevelBytes'])
    add('levels are contiguous and fill the file', a['LevelOffsets'] == [sum(expected[:l]) for l in range(L)] and sum(expected) == raw_size)
    add('every level edge divisible by 4 (whole blocks at every mip)', all((w >> l) % 4 == 0 and (h >> l) % 4 == 0 for l in range(L)))
    floats = array('f')
    floats.frombytes((folder / u['File']).read_bytes())
    add('UV float count equals Uv.Floats; all finite', len(floats) == u['Floats'] and all(math.isfinite(x) for x in floats), len(floats))
    coef = b['Coefficients']
    add('coefficient rows: 16 finite floats each (app loader)', len(coef) > 0 and all(len(r) == 16 and all(math.isfinite(x) for x in r) for r in coef), len(coef))
    bad = [k for k, rows in b['Meshes'].items() for p in rows if p[1] < 0 or p[1] + p[2] * 2 > len(floats)]
    add('every UV range inside the UV file (app loader)', not bad, bad[:5])
    bad = [k for k, n in b['Nodes'].items() if len(n) != 8 or n[0] < 0 or n[0] >= len(coef) or n[3] < 8 or n[1] + n[3] > w or n[2] + n[3] > h]
    add('every node: coefficient index in range, tile >= 8 px and inside the atlas (app loader)', not bad, bad[:5])
    return b, floats


def only_strays(distances_m, samples):
    """Samples are kept as the registries store them. One far outside the scene box cannot be among the nearest samples of a point in the
    scene while in-scene samples are closer than that gap; a few just past its edge are right for the place they stand at. Many there mean the
    volume and the scene do not lie on each other."""
    return sum(d < 100 for d in distances_m) <= samples / 200


def verify(out, map_path, *, write_preview=False):
    """lighting-verify: re-reads both products and checks them against the app loader's rules, the dumped sources and the scene."""
    out = Path(out).resolve()
    code = map_path.rstrip('/').split('/')[-1]
    folder = out / 'lighting' / 'source-lightmaps'
    scene = out / 'scene' / f'{code.lower()}-world.glb'
    checks = []
    add = lambda name, ok, detail=None: checks.append(dict(check=name, passed=bool(ok), detail=detail))
    scene_sha = sha256(scene)
    doc = scene_doc(scene)
    b, floats = check_app_format(folder, scene_sha, checks)
    skipped = []
    g = gpu_check(folder, out / 'lighting' / f"atlas-gpu-check-{b['Atlas']['Sha256'][:12]}.json")
    if g is None:
        skipped.append('GPU upload check: AtlasCheck.exe or the app binaries are absent (build AtlasCheck/build.ps1)')
    else:
        add('GPU accepts the atlas as the app uploads it (DXT5 per level) and returns every level byte for byte',
            g['ExitCode'] == 0 and g['Atlas']['FileSha256MatchesBindings'] and all(l['Identical'] for l in g['Levels']) and len(g['Levels']) == b['Atlas']['Levels'],
            dict(renderer=g['Gl']['Renderer'], version=g['Gl']['Version'], max_texture_size=g['Gl']['MaxTextureSize'], errors=g['Errors']))
    src = Sources(out)
    evidence = read_json(out / 'scene' / f'{code.lower()}-world.evidence.json')
    census = read_json(out / 'census' / 'census.json')
    w, h = b['Atlas']['Width'], b['Atlas']['Height']
    atlas = (folder / b['Atlas']['File']).read_bytes()
    levels = [atlas[o:o + n] for o, n in zip(b['Atlas']['LevelOffsets'], b['Atlas']['LevelBytes'])]
    # tiles: inside, non-overlapping, and holding exactly the source mips' raw blocks
    tiles = {t: v['Tile'] for t, v in b['Textures'].items()}
    check_tiles(b, levels, src, add)
    # nodes: independent recomputation from evidence + registries (no shared join code)
    comps = census_components(census)
    coef = b['Coefficients']
    vertex_counts = primitive_vertex_counts(doc)
    node_bad, coef_bad, shadow_valid, uv_out, uv_box, uv_rows = [], [], 0, 0, {}, []
    by_node = {p['node']: p for p in evidence['placements']}
    for k, n in b['Nodes'].items():
        p = by_node.get(int(k))
        if p is None:
            node_bad.append((k, 'no placement'))
            continue
        mid = (p.get('map_build_data_ids') or [''])[0]
        e, how = src.lookup(p['map_package'], mid)
        if e is None:
            node_bad.append((k, how))
            continue
        lm = e.get('LightMap') or {}
        if not lm or texture_key(lm['Textures'][0]['ObjectName']) not in tiles or tiles[texture_key(lm['Textures'][0]['ObjectName'])] != n[1:4]:
            node_bad.append((k, 'tile'))
            continue
        c = comps.get((p['map_package'].rsplit('/', 1)[-1], p['owner'], p['component'])) or {}
        bias = (e.get('PerInstanceLightmapData') or [])[p['instance_index']]['LightmapUVBias'] if c.get('InstanceCount') is not None else lm['CoordinateBias']
        if [lm['CoordinateScale']['X'], lm['CoordinateScale']['Y'], bias['X'], bias['Y']] != n[4:8]:
            node_bad.append((k, 'scale/bias'))
        want = [lm[a][i][c2] for a, i in (('ScaleVectors', 0), ('ScaleVectors', 1), ('AddVectors', 0), ('AddVectors', 1)) for c2 in 'XYZW']
        if coef[n[0]] != want:
            coef_bad.append(k)
        if any(lm.get('bShadowChannelValid') or []):
            shadow_valid += 1
        mesh = doc['nodes'][int(k)]['mesh']
        rows = b['Meshes'].get(str(mesh), [])
        if not rows or any(vertex_counts.get((mesh, pi)) != cnt for pi, _, cnt in rows):
            node_bad.append((k, 'uv rows'))
            continue
        if mesh not in uv_box:
            us = [floats[o + 2 * i] for _, o, cnt in rows for i in range(cnt)]
            vs = [floats[o + 2 * i + 1] for _, o, cnt in rows for i in range(cnt)]
            uv_box[mesh] = (min(us), max(us), min(vs), max(vs))
        u0, u1, v0, v1 = uv_box[mesh]
        us_ = sorted([u0 * n[4] + n[6], u1 * n[4] + n[6]])
        vs_ = sorted([v0 * n[5] + n[7], v1 * n[5] + n[7]])
        if us_[0] < -1e-3 or vs_[0] < -1e-3 or us_[1] > 1.001 or vs_[1] > 1.001:
            uv_out += 1
            authored = u0 < 0 or v0 < 0 or u1 > 1 or v1 > 1  # the mesh's own lightmap UVs leave 0..1
            uv_rows.append(dict(node=int(k), mesh=p['mesh'], source_uv_box=[u0, u1, v0, v1], texture_uv_box=[us_[0], us_[1], vs_[0], vs_[1]],
                                overrun=max(-us_[0], -vs_[0], us_[1] - 1, vs_[1] - 1), authored_outside_0_1=authored))
    add('every node binding equals its placement MapBuildDataId -> MeshBuildData (tile, scale, bias; ISM bias per instance)', not node_bad, node_bad[:10])
    add('every node coefficient row equals the HQ Scale/AddVectors of its MeshBuildData', not coef_bad, coef_bad[:10])
    add('no bound MeshBuildData has a valid shadow channel (no stationary-light shadow data is missing)', shadow_valid == 0, shadow_valid)
    # UE samples a lightmap where the mesh's UVs point; a UV authored outside 0..1 reads neighbouring texels there too. The
    # pipeline itself must never push an in-range UV out of its texture.
    add('bound lightmap UVs (uv*scale+bias) stay inside texture space [0,1] unless the mesh UVs themselves leave 0..1',
        all(r['authored_outside_0_1'] for r in uv_rows), dict(nodes_outside=uv_out, nodes=len(b['Nodes']), max_overrun=max([r['overrun'] for r in uv_rows], default=0),
                                                              rows=uv_rows[:40]))
    leaves = sum(1 for p in evidence['placements'] for pi, _ in enumerate(doc['meshes'][doc['nodes'][p['node']]['mesh']]['primitives']))
    lit = sum(1 for k in b['Nodes'] for pi, _, _ in b['Meshes'].get(str(doc['nodes'][int(k)]['mesh']), []))
    coverage = dict(placements=len(evidence['placements']), lightmapped_placements=len(b['Nodes']), node_primitives=leaves, lightmapped_node_primitives=lit,
                    scene_leaves=evidence['summary'].get('leaves'))
    # lights: mobility census (the bake is complete only for static lights)
    mobility = {}
    for lv in src.doc['Levels']:
        for li in lv.get('Lights') or []:
            j = read_json(src.folder / li['Written']['File'])
            props = j.get('Properties') or {}
            mob = str(props.get('Mobility', 'default')).split('::')[-1]
            key = f"{li['Class']} {mob}"
            mobility[key] = mobility.get(key, 0) + 1
    add('every sun/sky light is Static (baked into the lightmaps and volume)', all(m.split(' ')[1] == 'Static' for m in mobility if m.split(' ')[0] in ('DirectionalLightComponent', 'SkyLightComponent')), mobility)
    # volume
    vm = read_json(out / 'lighting' / 'source-volume' / 'volume-manifest.json')
    vb = (out / 'lighting' / 'source-volume' / 'volume-samples.bin').read_bytes()
    vf = array('f')
    vf.frombytes(vb)
    n = len(vf) // FLOATS_PER_SAMPLE
    add('volume: file is whole 31-float samples, all finite, SHA-256 as the manifest', len(vb) % (FLOATS_PER_SAMPLE * 4) == 0 and len(vb) > 0 and all(math.isfinite(x) for x in vf) and hashlib.sha256(vb).hexdigest() == vm['Sha256'] and n == vm['Samples'], n)
    plan = {l['package']: l for l in read_json(out / 'plan' / 'levels.json')}
    want = sum(len(volume_rows(src.registry(l))) for l in src.registries if plan.get(l, {}).get('include'))
    add('volume: sample count equals the HQ samples of every included level', n == want, [n, want])
    add('volume: every radius positive', all(vf[i * FLOATS_PER_SAMPLE + 3] > 0 for i in range(n)))
    lo, hi = evidence['summary']['bounds_ue_cm']
    outside, at = [], 0
    for name, cnt in vm['Levels'].items():
        for i in range(at, at + cnt):
            q = [vf[i * FLOATS_PER_SAMPLE + a] for a in range(3)]
            gap = math.sqrt(sum(max(lo[a] - q[a], 0, q[a] - hi[a]) ** 2 for a in range(3)))
            if gap > 1000:
                outside.append(dict(level=name, position_ue_cm=q, distance_to_scene_box_m=round(gap / 100, 1)))
        at += cnt
    add('volume: samples outside the scene bounds (+10 m) are at least 100 m from the scene box, or a few strays',
        only_strays([o['distance_to_scene_box_m'] for o in outside], n), dict(outside=len(outside), samples=n, nearest_m=min([o['distance_to_scene_box_m'] for o in outside], default=None),
                                                                     by_level={l: sum(1 for o in outside if o['level'] == l) for l in {o['level'] for o in outside}}, rows=outside[:12]))
    # visual check of the raw blocks (colour endpoints only); opt-in because pure-Python decoding is slow
    preview = None
    if write_preview or os.environ.get('MVM_LIGHTING_PREVIEW') == '1':
        preview_level = min(4, b['Atlas']['Levels'] - 1)
        preview = out / 'lighting' / f'atlas-level{preview_level}-dxt5-rgb.png'
        if not preview.exists():
            dxt5_png(levels[preview_level], w >> preview_level, h >> preview_level, preview)
    result = dict(schema='mapkit-lighting-verification/1', map=map_path, passed=sum(c['passed'] for c in checks), of=len(checks), skipped=skipped, coverage=coverage,
                  lights=mobility, preview_png=str(preview) if preview is not None else None, checks=checks)
    path = out / 'lighting' / 'verification.json'
    write_json(path, result, overwrite=True)  # the current verdict (like the geometry verify); rerun after any change
    if result['passed'] == result['of']:
        handoff(out, map_path, src, b, vm)
    log(f'lighting-verify: {result["passed"]}/{result["of"]} passed, {len(skipped)} skipped -> {path}')
    for c in checks:
        if not c['passed']:
            log('  FAILED', c['check'], json.dumps(c['detail'])[:300])
    return result


def handoff(out, map_path, src, bindings, volume_manifest):
    """lighting/map-pack-layers.json: the Studio map-pack layer specs (tools/replaykit README: `lightmaps`, `volume`) for these
    products, with pack-relative file names, plus the dumped sun/sky light components the `sun` layer is built from. The app
    uploads lightmaps only when the pack also has a `sun` layer (its sky radiance scales the lightmap specular)."""
    out = Path(out)
    lm, vol = out / 'lighting' / 'source-lightmaps', out / 'lighting' / 'source-volume'
    lights = []
    for lv in src.doc['Levels']:
        for li in lv.get('Lights') or []:
            if li['Class'] in ('DirectionalLightComponent', 'SkyLightComponent'):
                j = read_json(src.folder / li['Written']['File'])
                p = j.get('Properties') or {}
                lights.append(dict(cls=li['Class'], level=lv['Level'], owner=li['Owner'], outer=(j.get('Outer') or {}).get('ObjectName'), file=str(src.folder / li['Written']['File']),
                                   sha256=li['Written']['Sha256'], mobility=p.get('Mobility'), intensity=p.get('Intensity'), light_color=p.get('LightColor'),
                                   indirect_lighting_intensity=p.get('IndirectLightingIntensity'), source_type=p.get('SourceType'), cubemap=(p.get('Cubemap') or {}).get('ObjectPath')))
    doc = dict(schema='mapkit-lighting-layers/1', map=map_path, scene_sha256=bindings['SceneSha256'],
               copy_into_pack={'lightmaps/': str(lm), 'volume/': str(vol)},
               layers=dict(lightmaps=dict(file='lightmaps/lightmap-bindings.json', sha256=sha256(lm / 'lightmap-bindings.json')),
                           volume=dict(file='volume/volume-samples.bin', sha256=volume_manifest['Sha256'])),
               files={f'lightmaps/{f.name}': dict(bytes=f.stat().st_size, sha256=sha256(f)) for f in sorted(lm.iterdir())} | {f'volume/{f.name}': dict(bytes=f.stat().st_size, sha256=sha256(f)) for f in sorted(vol.iterdir())},
               sun_and_sky_light_components=lights,
               note='Hard-link (or copy) each folder into the pack under the named sub-folder and pass `layers` to make_map_pack.py --layers. '
                    'GpuWorldRenderer uploads lightmaps only with a `sun` layer {sun, sky}: the listed component JSONs are the file format of that layer '
                    '(the Pearl dump parses equal to the source-lighting files of the app). Choosing between several SkyLights is a rule of that layer, not decided here.')
    write_json(out / 'lighting' / 'map-pack-layers.json', doc, overwrite=True)
    log('handoff ->', out / 'lighting' / 'map-pack-layers.json')


# ---------------------------------------------------------------------------------------------------------------- compare
def compare(out, map_path, reference, ref_lightmaps, ref_volume, ref_builtdata, atlas_max=16384):
    """lighting-compare (validation map): (1) the new dump against an earlier registry/mip dump; (2) the app's lightmap
    bindings regenerated for the reference scene from the new dump and the census join, using the app's own UV layout;
    (3) the app's volume rebuilt from the new dump in the app manifest's level order."""
    out = Path(out)
    code = map_path.rstrip('/').split('/')[-1]
    src = Sources(out, legacy_guid_fallback=True)
    results = dict(schema='mapkit-lighting-compare/1', map=map_path, reference=str(reference), reference_sha256=sha256(reference))
    # (1) dumps
    if ref_builtdata:
        regs, mips = dict(levels=0, mesh_equal=0, mesh_different=[], volume_equal=0, light_equal=0, missing=[]), dict(files=0, equal=0, different=[], missing=[])
        stems = {lv['BuiltData'].rsplit('/', 1)[-1][:-len('.uasset')]: lv['Level'] for lv in src.doc['Levels'] if lv['Level'] in src.registries}
        for folder in ref_builtdata:
            for f in sorted(Path(folder).glob('*_BuiltData-*-*_BuiltData.json')):
                d = read_json(f)
                if d.get('Type') != 'MapBuildDataRegistry':
                    continue
                if d['Name'] not in stems:
                    regs['missing'].append(d['Name'])
                    continue
                new = src.registry(stems[d['Name']])
                regs['levels'] += 1
                for k, v in (d.get('MeshBuildData') or {}).items():
                    if (new.get('MeshBuildData') or {}).get(k) == v:
                        regs['mesh_equal'] += 1
                    else:
                        regs['mesh_different'].append(k)
                regs['volume_equal'] += d.get('LevelPrecomputedLightVolumeBuildData') == new.get('LevelPrecomputedLightVolumeBuildData')
                regs['light_equal'] += d.get('LightBuildData') == new.get('LightBuildData')
            for f in sorted(Path(folder).glob('*-mip*.bin')):
                stem, mip = f.stem.rsplit('-mip', 1)
                pkg, export = stem.split('-', 1)
                key = f'{pkg}:{export}'
                mips['files'] += 1
                if key not in src.textures or not any(m['Mip'] == int(mip) for m in src.textures[key]['Mips']):
                    mips['missing'].append(f.name)
                elif sha256(f) == [m for m in src.textures[key]['Mips'] if m['Mip'] == int(mip)][0]['Written']['Sha256']:
                    mips['equal'] += 1
                else:
                    mips['different'].append(f.name)
        regs['mesh_different'] = regs['mesh_different'][:50]
        mips['different'], mips['missing'] = mips['different'][:50], mips['missing'][:50]
        results['dump_vs_reference_dump'] = dict(registries=regs, mips=mips)
    # (2) lightmaps for the reference scene
    ref_b = json.loads((Path(ref_lightmaps) / 'lightmap-bindings.json').read_text())
    target = out / 'lighting-compare' / 'source-lightmaps'
    n = 1
    while target.exists():
        n += 1
        target = out / 'lighting-compare' / f'source-lightmaps-r{n}'
    census = read_json(out / 'census' / 'census.json')
    rows = join_rows_from_extras(scene_doc(reference), census)
    ev = build_lightmaps(target, code, reference, rows, src, ref_b, Path(ref_lightmaps) / ref_b['Uv']['File'], atlas_max)
    new_b = json.loads((target / 'lightmap-bindings.json').read_text())
    files = {}
    for name in ('lightmap-bindings.json', 'lightmap-atlas.bin', 'lightmap-uv.bin'):
        files[name] = dict(reference=sha256(Path(ref_lightmaps) / name), regenerated=sha256(target / name))
        files[name]['identical'] = files[name]['reference'] == files[name]['regenerated']
    fields = {k: new_b[k] == ref_b[k] for k in ref_b}
    node_diff = sorted(set(ref_b['Nodes']) ^ set(new_b['Nodes']), key=int)
    results['lightmaps'] = dict(files=files, fields_equal=fields, nodes=[len(ref_b['Nodes']), len(new_b['Nodes'])], node_key_differences=node_diff[:50],
                                node_value_differences=[k for k in ref_b['Nodes'] if k in new_b['Nodes'] and ref_b['Nodes'][k] != new_b['Nodes'][k]][:50],
                                textures=[len(ref_b['Textures']), len(new_b['Textures'])], coefficients=[len(ref_b['Coefficients']), len(new_b['Coefficients'])],
                                regenerated=str(target), evidence={k: ev[k] for k in ('join_rows', 'nodes', 'stats', 'atlas', 'texture_sizes')})
    # (3) volume in the reference manifest's level order
    ref_m = read_json(Path(ref_volume) / 'volume-manifest.json')
    stems = {lv['BuiltData'].rsplit('/', 1)[-1][:-len('.uasset')]: lv['Level'] for lv in src.doc['Levels'] if lv['Level'] in src.registries}
    rows_v, per = [], {}
    for name in ref_m['Levels']:
        r = volume_rows(src.registry(stems[name]))
        per[name] = [ref_m['Levels'][name], len(r)]
        rows_v += r
    data = pack_rows(rows_v)
    results['volume'] = dict(reference_sha256=ref_m['Sha256'], reference_file_sha256=sha256(Path(ref_volume) / 'volume-samples.bin'), regenerated_sha256=hashlib.sha256(data).hexdigest(),
                             identical=hashlib.sha256(data).hexdigest() == ref_m['Sha256'], samples=[ref_m['Samples'], len(rows_v)], per_level=per)
    gen = out / 'lighting' / 'source-volume' / 'volume-manifest.json'
    if gen.exists():
        g = read_json(gen)
        results['volume']['generalized_rule'] = dict(samples=g['Samples'], extra_levels={k: v for k, v in g['Levels'].items() if k not in ref_m['Levels']},
                                                     missing_levels=[k for k in ref_m['Levels'] if k not in g['Levels']], excluded=g['ExcludedLevelsWithSamples'])
    path = out / 'lighting-compare' / 'lighting-compare.json'
    n = 1
    while path.exists():
        n += 1
        path = out / 'lighting-compare' / f'lighting-compare-r{n}.json'
    write_json(path, results)
    log('lighting-compare ->', path)
    log(' dump:', json.dumps(results.get('dump_vs_reference_dump'))[:600])
    log(' lightmaps:', json.dumps(results['lightmaps']['files']), json.dumps(results['lightmaps']['fields_equal']))
    log(' volume:', results['volume']['identical'], results['volume']['samples'])
    return results
