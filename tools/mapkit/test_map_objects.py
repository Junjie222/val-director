"""Made-up data: which map parts become objects of their own, where they stand, and how they reach the map pack."""
import copy
import json
import math
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import mk_assemble  # noqa: E402
import mk_backdrop  # noqa: E402
import mk_objects  # noqa: E402
from mk_common import sha256  # noqa: E402
from mk_glb import Glb, GlbWriter  # noqa: E402

MAP, GAME = '/Game/Maps/Canyon/Canyon', 'ShooterGame/Content/'
GLASS, DOOR, STONE = GAME + 'Props/Glass', GAME + 'Props/Door', GAME + 'Props/Stone_MI'
PLAY, ART, EXTRA, OLD = ('%sMaps/Canyon/Canyon_%s.umap' % (GAME, n) for n in ('Gameplay', 'Art_ASite', 'Art_VFX', 'Design_Blockout'))
QUARTER = [0, 0, math.sqrt(.5), math.sqrt(.5)]


def part(owner, cls, component, at, mesh=GLASS, level=PLAY, turn=(0, 0, 0, 1), **flags):
    return dict(Level=level, Owner=owner, OwnerClass=cls, Component=component, ComponentType='StaticMeshComponent', Mesh=mesh + '.uasset', Overrides=[],
                TranslationUECm=at, RotationUEQuat=list(turn), Scale3D=[1, 1, 1], WorldBasisPointsUECm=None, Flags=flags, OwnerFlags={}, InstanceCount=None, InstanceMatrices=None)


def census():
    return dict(Schema='mapkit-census/1', Map=MAP, Levels=[dict(Package=p, StreamingClass='LevelStreamingDynamic' if p == OLD else 'LevelStreamingAlwaysLoaded') for p in (PLAY, ART, EXTRA, OLD)],
                Meshes={m + '.uasset': dict(Slots=[dict(Index=0, Material=STONE + '.uasset')], Sections=[dict(MaterialIndex=0, NumTriangles=1)], Triangles=n) for m, n in ((GLASS, 1), (GAME + 'Props/VFX/Water', 1), (DOOR, 1), (GAME + 'Props/Ground', 1000))},
                Components=[part('RespawningGlass_2', 'RespawningGlass_C', 'Left', [1000, 200, 50]), part('RespawningGlass_2', 'RespawningGlass_C', 'Right', [1100, 200, 50]),
                            part('RespawningGlass_2', 'RespawningGlass_C', 'Broken', [1000, 200, 50], bHiddenInGame=True), part('DescentBox_v9', 'DescentBox_v9_C', 'Door', [0, 0, 400], DOOR),
                            part('StaticMeshActor_7', 'DroppableDoorCover_C', 'Frame', [0, 0, 400]),
                            part('WindowShieldA', 'WindowShield_C', 'Shield', [5, 5, 5]), part('RespawningGlass_0', 'RespawningGlass_C', 'Left', [1000, 200, 50], level=OLD),
                            part('Ground', 'StaticMeshActor', 'Mesh', [0, 0, 0], GAME + 'Props/Ground', ART), part('Bridge_1', 'Drawbridge_C', 'Leaf', [0, 0, 0]), part('Hum', 'DoorSoundVolume_C', 'Box', [0, 0, 0]),
                            part('Pond', 'StaticMeshActor', 'Mesh', [0, 0, 0], GAME + 'Props/VFX/Water', EXTRA), part('Pot', 'BP_Breakable_Pot_C', 'Original_Mesh', [0, 0, 0], level=ART),
                            *[dict(part(name, 'BP_Breakable_Salt_C', piece, [at[0], at[1], at[2] + up * size], mesh, EXTRA, turn), Scale3D=[size] * 3)
                              for name, at, turn, size in (('Salt1', [10, 0, 0], [0, 0, 0, 1], 1), ('Salt2', [50, 60.004, 70.0031], QUARTER, 2))
                              for piece, up, mesh in (('Original_Mesh', 0, DOOR), ('Hat', 30, GLASS))]])


def triangle(name):
    w = GlbWriter(dict(version='2.0'))
    w.doc['materials'].append(dict(name=name))
    w.doc['meshes'].append(dict(primitives=[dict(attributes=dict(POSITION=w.floats([0, 0, 0, 1, 0, 0, 0, 1, 0], 'VEC3', True), TEXCOORD_0=w.floats([0, 0, 1, 0, 0, 1], 'VEC2')), indices=w.indices([0, 1, 2]), material=0)]))
    w.doc['nodes'].append(dict(mesh=0))
    w.doc['scenes'][0]['nodes'].append(0)
    return w.encode()[0]


class Exporter:
    """Stands in for the guarded exporter: writes what the installed game would give for each item."""

    def __init__(self, missing=()):
        self.runs, self.missing = [], missing

    def __call__(self, out, code, items, stage, purpose):
        self.runs.append([i['path'] for i in items])
        folder = Path(out) / stage / 'export' / f'run-{len(self.runs)}'
        outputs, rows = [], []

        def write(relative, data):
            path = folder / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data if isinstance(data, bytes) else json.dumps(data).encode())
            outputs.append(dict(Path=relative, Sha256=sha256(path), Bytes=path.stat().st_size))
        for item in items:
            package = item['path'][:-7]
            rows.append(dict(Path=item['path'], Passed=package not in self.missing, Error='missing'))
            if package in self.missing:
                continue
            if item['kind'] == 'static_mesh':
                write(f'export/{package}.glb', triangle('Stone_MI'))
            if item['kind'] == 'material_instance':
                assert item['inherited'] is True, 'a picture a material takes from another one would be lost'
                write(f'export/{package}.json', dict(Parameters=dict(Colors=dict(DiffuseColor=dict(R=1, G=0, B=0))), Textures={}))
                write(f'materials/{package}.properties.json', dict(Type='Material', Name='Stone_MI', Properties={}))
        write('provenance.json', dict(Items=rows, Outputs=list(outputs)))
        return folder


class MapObjectTests(unittest.TestCase):
    def run_stage(self, data=None, missing=()):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        out = Path(temporary.name)
        (out / 'census').mkdir()
        (out / 'census' / 'census.json').write_text(json.dumps(data or census()))
        exporter = Exporter(missing)
        with mock.patch.object(mk_objects, 'run_job', exporter):
            return out, mk_objects.objects(out, MAP), exporter

    def test_objects_of_the_level(self):
        out, report, exporter = self.run_stage()
        self.assertEqual((report['passed'], report['built'], report['left_out'], report['state_not_read']), (report['total'], 5, [], {'Drawbridge_C': 1, 'WindowShield_C': 1}))
        listed = json.loads((out / 'objects' / 'pack' / 'objects.json').read_text())
        self.assertEqual((listed['schema'], listed['codename'], listed['not_read'], listed['left_out']), ('mvm-map-object-assets-1', 'Canyon', ['Bridge_1', 'WindowShieldA'], {'water': 1}))
        salt, turned, door, glass, frame = listed['objects']
        self.assertEqual((glass['actor_name'], glass['location'], 'move' in glass), ('RespawningGlass_2', [1050, 200, 50], False))  # the hidden part does not count
        self.assertEqual((door['actor_name'], door['location'], door['move'], door['move_curve'][-1]), ('DescentBox_v9', [0, 0, 400], [0, 0, -300], [1, 1]))
        self.assertEqual((frame['actor_name'], 'move' in frame), ('StaticMeshActor_7', False))  # the door's frame stays
        nodes = Glb.read(out / 'objects' / 'pack' / glass['file']).doc['nodes']
        self.assertEqual([[round(v, 6) for v in n['matrix'][12:15]] for n in nodes], [[-.5, 0, 0], [.5, 0, 0]])
        # The pot stands in an art level, so the world scene has it; the salt figures stand in a level the world leaves out, and share one mesh.
        self.assertEqual([(o['actor_name'], o['location'], o['rotation'], o['scale']) for o in (salt, turned)], [('Salt1', [10, 0, 0], [0, 0, 0], [1] * 3), ('Salt2', [50, 60, 70], [0, 90, 0], [2] * 3)])
        self.assertEqual((salt['file'], report['meshes']), (turned['file'], 4))
        nodes = Glb.read(out / 'objects' / 'pack' / salt['file']).doc['nodes']
        self.assertEqual([[round(v, 6) for v in n['matrix'][12:15]] for n in nodes], [[0, 0, 0], [0, .3, 0]])
        self.assertEqual(len({p for run in exporter.runs for p in run}), sum(map(len, exporter.runs)))  # nothing is exported twice

    def test_handoff_pins_every_file(self):
        out, _, _ = self.run_stage()
        handoff = json.loads((out / 'objects' / 'map-pack-layers.json').read_text())
        folder = Path(handoff['copy_into_pack']['map-objects'])
        self.assertEqual({'map-objects/' + p.name: sha256(p) for p in folder.iterdir()}, {k: v['sha256'] for k, v in handoff['files'].items()})
        self.assertEqual(handoff['layers']['objects']['sha256'], handoff['files']['map-objects/objects.json']['sha256'])

    def test_exporter_is_called_with_its_output_folder(self):
        with tempfile.TemporaryDirectory() as folder:
            out, calls = Path(folder), []

            def run(exe, arguments, timeout):
                calls.append(arguments)
                arguments[1].mkdir()
                (arguments[1] / 'provenance.json').write_text('{}')
                return 0, ['exit=0']
            with mock.patch.object(mk_backdrop, 'run_native', run):
                made = mk_backdrop.run_job(out, 'Canyon', [dict(kind='static_mesh', path=GLASS + '.uasset')], 'objects', 'Test')
                self.assertEqual(mk_backdrop.run_job(out, 'Canyon', [dict(kind='static_mesh', path=GLASS + '.uasset')], 'objects', 'Test'), made)  # a finished one is reused
            self.assertEqual([(a[0].parent.name, a[1], a[2]) for a in calls], [('jobs', made, made.parent.resolve())])

    def test_glass_without_a_picture_can_be_seen_through(self):
        with tempfile.TemporaryDirectory() as folder:
            def material(name, blend, **scalars):
                path = Path(folder) / (name + '.json')
                path.write_text(json.dumps(dict(Textures={}, Parameters=dict(BlendMode=blend, Colors=dict(DiffuseColor=dict(R=0, G=0, B=1)), Scalars=scalars))))
                return (GAME + name).lower(), dict(path=str(path))
            json_files = dict([material('Pane', 2, Opacity_Near=.1, Opacity_Near_Max=22, Opacity_Far=.8), material('Thin', 2, Opacity_Near=.25), material('Own', 2, Opacity=.7, Opacity_Near=.1), material('Solid', 0, Opacity_Near=.1)])
            read = mk_assemble.Materials(dict(json=json_files, props={}, png={}))
            self.assertEqual([read.resolve(GAME + n + '.uasset')['opacity'] for n in ('Pane', 'Thin', 'Own', 'Solid')], [.45, .25, .7, 1.0])

    def test_missing_mesh_leaves_only_that_object_out(self):
        _, report, _ = self.run_stage(missing=(DOOR,))
        self.assertEqual((report['built'], len(report['left_out']), report['passed']), (2, 2, report['total']))

    def test_map_without_such_objects(self):
        data = copy.deepcopy(census())
        data['Components'] = [c for c in data['Components'] if c['Level'] == ART]
        out, report, exporter = self.run_stage(data)
        self.assertEqual((report['built'], report['passed'], exporter.runs), (0, report['total'], []))
        self.assertEqual(json.loads((out / 'objects' / 'pack' / 'objects.json').read_text())['objects'], [])


if __name__ == '__main__':
    unittest.main()
