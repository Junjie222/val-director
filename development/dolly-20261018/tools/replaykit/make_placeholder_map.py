"""Write a PLACEHOLDER map pack for a map whose geometry has not been exported yet.

It is not map geometry: it is a coarse walk-footprint built only from the replay's recorded player roots. Every 200 cm cell that a
recorded capsule centre visited becomes one flat tile at that cell's 10th-percentile capsule height minus the measured 100.15 cm
standing half-height (crouches, jumps and stairs make this approximate). Tiles alternate two greys so depth reads in the flat,
unlit-by-source renderer. The app treats a pack with "placeholder": true as a stand-in that any real map pack of the same codename
replaces, and says so in the UI.

  python -B make_placeholder_map.py <new-pack-dir> <source-match-dir> --codename Rook --name Corrode

glTF axes: the app maps glTF (x, y, z) metres to native (x*100, -z*100, y*100) cm and native = UE (x, -y, z), so glTF = UE (x, z, y)/100.
"""
import argparse, hashlib, json, pathlib, struct
def sha(p): return hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()
CELL, HALF = 200.0, 100.15
def tracks(path):
    b = pathlib.Path(path).read_bytes(); assert b[:8] == b'MVMTRK1\0' and struct.unpack_from('<I', b, 8)[0] == 1
    n_players = struct.unpack_from('<I', b, 12)[0]
    for i in range(n_players):
        guid, n, off = struct.unpack_from('<iiq', b, 16+16*i)
        at = off+4*n+4*n; xs = struct.unpack_from(f'<{n}i', b, at); ys = struct.unpack_from(f'<{n}i', b, at+4*n); zs = struct.unpack_from(f'<{n}i', b, at+8*n)
        yield guid, xs, ys, zs
def main():
    ap = argparse.ArgumentParser(); ap.add_argument('out'); ap.add_argument('match'); ap.add_argument('--codename', required=True); ap.add_argument('--name', required=True)
    a = ap.parse_args(); out = pathlib.Path(a.out).resolve()
    if out.exists(): raise SystemExit('pack folder must be new')
    md = json.loads((pathlib.Path(a.match)/'match-data.json').read_text(encoding='utf-8'))
    cells = {}
    for guid, xs, ys, zs in tracks(pathlib.Path(a.match)/'player-tracks.bin'):
        for x, y, z in zip(xs, ys, zs):
            ux, uy, uz = x/100, y/100, z/100
            if abs(ux) > 30000 or abs(uy) > 30000 or uz < -20000: continue  # off-map arenas are not ground
            cells.setdefault((int(ux//CELL), int(uy//CELL)), []).append(uz)
    pos, nrm, idx = [[], []], [[], []], [[], []]
    for (cx, cy), zs in sorted(cells.items()):
        if len(zs) < 3: continue
        zs.sort(); floor = zs[len(zs)//10]-HALF; m = (cx+cy) & 1; base = len(pos[m])//3
        for dx, dy in ((0, 0), (1, 0), (1, 1), (0, 1)):
            ux, uy = (cx+dx)*CELL, (cy+dy)*CELL; pos[m] += [ux/100, floor/100, uy/100]; nrm[m] += [0, 1, 0]
        idx[m] += [base, base+2, base+1, base, base+3, base+2]  # counter-clockwise seen from +y (up)
    blob = bytearray(); views, accessors, primitives = [], [], []
    def add(data, fmt, target):
        while len(blob) % 4: blob.append(0)
        off = len(blob); blob.extend(struct.pack(f'<{len(data)}{fmt}', *data)); views.append({'buffer': 0, 'byteOffset': off, 'byteLength': len(data)*4, 'target': target}); return len(views)-1
    for m in (0, 1):
        if not idx[m]: continue
        p = pos[m]; mins = [min(p[i::3]) for i in range(3)]; maxs = [max(p[i::3]) for i in range(3)]
        vp = add(p, 'f', 34962); vn = add(nrm[m], 'f', 34962); vi = add(idx[m], 'I', 34963)
        accessors += [{'bufferView': vp, 'componentType': 5126, 'count': len(p)//3, 'type': 'VEC3', 'min': mins, 'max': maxs},
                      {'bufferView': vn, 'componentType': 5126, 'count': len(p)//3, 'type': 'VEC3'},
                      {'bufferView': vi, 'componentType': 5125, 'count': len(idx[m]), 'type': 'SCALAR'}]
        primitives.append({'attributes': {'POSITION': len(accessors)-3, 'NORMAL': len(accessors)-2}, 'indices': len(accessors)-1, 'material': m})
    note = f'PLACEHOLDER for {a.name} ({a.codename}): walk footprint from recorded player roots, not map geometry.'
    doc = {'asset': {'version': '2.0', 'generator': 'make_placeholder_map.py', 'extras': {'mvmScopeNote': note}},
           'scene': 0, 'scenes': [{'nodes': [0]}], 'nodes': [{'mesh': 0, 'name': 'placeholder_footprint'}], 'meshes': [{'primitives': primitives}],
           'materials': [{'name': 'Placeholder_Light', 'pbrMetallicRoughness': {'baseColorFactor': [.62, .62, .6, 1], 'metallicFactor': 0, 'roughnessFactor': 1}, 'doubleSided': True},
                         {'name': 'Placeholder_Dark', 'pbrMetallicRoughness': {'baseColorFactor': [.42, .42, .41, 1], 'metallicFactor': 0, 'roughnessFactor': 1}, 'doubleSided': True}],
           'accessors': accessors, 'bufferViews': views, 'buffers': [{'byteLength': len(blob)}]}
    js = json.dumps(doc, separators=(',', ':')).encode(); js += b' '*((4-len(js) % 4) % 4)
    while len(blob) % 4: blob.append(0)
    glb = struct.pack('<III', 0x46546C67, 2, 12+8+len(js)+8+len(blob))+struct.pack('<II', len(js), 0x4E4F534A)+js+struct.pack('<II', len(blob), 0x004E4942)+bytes(blob)
    out.mkdir(parents=True); (out/'scene.glb').write_bytes(glb)
    tiles = sum(len(i) for i in idx)//6
    manifest = {'schema': 'mvm-map-pack-1', 'codename': a.codename, 'name': a.name, 'placeholder': True, 'note': note,
                'scene': {'file': 'scene.glb', 'sha256': sha(out/'scene.glb'), 'leaves': len(primitives), 'tiles': tiles},
                'source_match_data_sha256': sha(pathlib.Path(a.match)/'match-data.json'), 'source_replay_sha256': md['source_replay_sha256'], 'layers': {},
                'tools': {'builder': {'file': str(pathlib.Path(__file__).resolve()), 'sha256': sha(__file__)}}}
    (out/'map-manifest.json').write_text(json.dumps(manifest, indent=1)+'\n', encoding='utf-8')
    print(json.dumps({'pack': str(out), 'tiles': tiles, 'leaves': len(primitives), 'bytes': len(glb)}))
if __name__ == '__main__': main()
