"""mapkit far scenery (stdlib only): mountains and backdrop cards that stand farther out than the ordinary world.

The app holds the world within 10 km of the map's origin and draws up to 32 named pieces as far as 15 km behind it. The
assembler asks place() about every piece that reaches past 10 km: near, far (kept and named in <scene>/far-vistas.json,
which the geometry check, the packager and the app read) or beyond (cannot be shown; left out and counted)."""
import sys
from pathlib import Path

from mk_common import sha256, write_json
from mk_glb import Glb

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from replaykit.make_map_pack import FAR_VISTA_COORDINATE_LIMIT_CM, WORLD_COORDINATE_LIMIT_CM

MAX_PIECES = 32
FILE = 'far-vistas.json'
TOO_FAR = 'farther-than-the-app-draws'


def reach(points, matrix):
    """Largest distance along any axis, in centimetres, of flat glTF points placed by a column-major matrix."""
    return 100 * max(max(abs(matrix[a] * x + matrix[a + 4] * y + matrix[a + 8] * z + matrix[a + 12])
                         for x, y, z in zip(points[::3], points[1::3], points[2::3])) for a in range(3))


def corner_reach(doc, prims, matrix):
    """The same for the corners of the pieces' boxes: never too small, and cheap."""
    points = []
    for prim in prims:
        a = doc['accessors'][prim['attributes']['POSITION']]
        lo, hi = a['min'], a['max']
        points += [v for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2]) for v in (x, y, z)]
    return reach(points, matrix)


def exact_reach(glb, prims, matrix):
    return max(reach(glb.accessor(p['attributes']['POSITION'])[2], matrix) for p in prims)


def place(writer, prims, matrix, named):
    """'near', 'far' or 'beyond' for one node of the scene being written; named = far pieces already kept."""
    if corner_reach(writer.doc, prims, matrix) <= WORLD_COORDINATE_LIMIT_CM:
        return 'near'
    glb = Glb.__new__(Glb)
    glb.doc, glb.blob = writer.doc, memoryview(writer.bin)
    try:
        distance = exact_reach(glb, prims, matrix)
        if distance <= WORLD_COORDINATE_LIMIT_CM:
            return 'near'
        solid = all(writer.doc['materials'][p['material']].get('alphaMode', 'OPAQUE') in ('OPAQUE', 'MASK') for p in prims if 'material' in p)
        if distance > FAR_VISTA_COORDINATE_LIMIT_CM or not solid or named >= MAX_PIECES or not _shows(glb, prims, matrix):
            return 'beyond'
        return 'far'
    finally:
        glb.blob.release()


def _shows(glb, prims, matrix):
    """Whether a triangle with an area has a corner past the ordinary world (the packager's and the app's own rule)."""
    for prim in prims:
        pos, idx = glb.accessor(prim['attributes']['POSITION'])[2], glb.accessor(prim['indices'])[2]
        world = [[100 * (matrix[a] * pos[v] + matrix[a + 4] * pos[v + 1] + matrix[a + 8] * pos[v + 2] + matrix[a + 12]) for a in range(3)]
                 for v in range(0, len(pos), 3)]
        for t in range(0, len(idx), 3):
            a, b, c = (world[i] for i in idx[t:t + 3])
            if max(abs(v) for p in (a, b, c) for v in p) <= WORLD_COORDINATE_LIMIT_CM:
                continue
            ab, ac = [q - p for p, q in zip(a, b)], [q - p for p, q in zip(a, c)]
            if sum((ab[j] * ac[k] - ab[k] * ac[j]) ** 2 for j, k in ((1, 2), (2, 0), (0, 1))) >= 1e-12:
                return True
    return False


def record(scene_dir, glb_path, rows):
    """Names the far pieces of a finished scene file; nothing is written when it has none."""
    if rows:
        write_json(Path(scene_dir) / FILE, dict(schema='mapkit-far-vistas/1', scene_sha256=sha256(glb_path), far_vistas=rows), overwrite=True)


def recorded(out):
    """The list the assembler wrote for this pass, or None."""
    path = Path(out) / 'scene' / FILE
    return path if path.is_file() else None
