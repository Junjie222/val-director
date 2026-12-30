"""Made-up data: the steam and sparks a map places itself, from the level to the map pack."""
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import mk_objects  # noqa: E402
import mk_particles  # noqa: E402
import package_generated_map as package  # noqa: E402
from mk_common import sha256  # noqa: E402
from test_map_objects import ART, EXTRA, GAME, MAP, PLAY, part  # noqa: E402

FOLDER = 'Props/VFX/'


def ref(kind, path, name):
    return dict(ObjectName=f"{kind}'{name}'", ObjectPath=path)


def objects(*rows):
    return [dict(Ordinal=i, Name=n, Type=t, Data=dict(Type=t, Name=n, Properties=p)) for i, (n, t, p) in enumerate(rows)]


def system(name):
    own = '/Game/' + FOLDER + name
    return dict(Kind='particle', Objects=objects(
        (name, 'ParticleSystem', dict(Emitters=[ref('ParticleSpriteEmitter', own + '.1', 'E')])), ('E', 'ParticleSpriteEmitter', dict(EmitterName='Puff', LODLevels=[ref('ParticleLODLevel', own + '.2', 'L')])),
        ('L', 'ParticleLODLevel', dict(RequiredModule=ref('ParticleModuleRequired', own + '.3', 'R'), SpawnModule=ref('ParticleModuleSpawn', own + '.4', 'P'), Modules=[])),
        ('R', 'ParticleModuleRequired', dict(Material=ref('Material', '/Game/' + FOLDER + 'M_Puff.0', 'M_Puff'))),
        ('P', 'ParticleModuleSpawn', dict(Rate=dict(Distribution=ref('DistributionFloatConstant', own + '.5', 'D'), Table={}))), ('D', 'DistributionFloatConstant', dict(Constant=5.0))))


def native(components, exported, calls, code=0):
    def run(exe, arguments, timeout):
        request, target = json.loads(Path(arguments[0]).read_text()), Path(arguments[1])
        calls.append(request)
        target.mkdir(parents=True)
        if 'levels' in request:
            (target / 'env.json').write_text(json.dumps(dict(Map=MAP, Levels=[dict(Level=level, Components=components) for level in request['levels']])))
            return 0, ['exit=0']
        rows = []
        for name in request['roots']:
            if name not in exported:
                rows.append(dict(Package='/Game/' + name[len(GAME):-7], Kind='particle', File=None, Files=[], Error='broken'))
                continue
            path = target / 'packages' / (name[:-7] + '.json')
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(json.dumps(dict(Package='/Game/' + name[len(GAME):-7], **system(name.rsplit('/', 1)[-1][:-7]))))
            rows.append(dict(Package='/Game/' + name[len(GAME):-7], Kind='particle', File=f'packages/{name[:-7]}.json', Files=[], Error=None))
        if code == 0:
            (target / 'export-results.json').write_text(json.dumps(dict(Schema='mvm-effect-export-1', Failed=False, Classes=[], Unreadable=[], Enums={}, Packages=rows)))
        return code, [f'exit={code}']
    return run


def placed(owner, name, **more):
    flags = {k: more.pop(k) for k in ('bHidden',) if k in more}
    return dict(Owner=owner, Export='ParticleSystemComponent0', OwnerFlags=flags, Transform=dict(TranslationUECm=[1, 2, 3], RotationUEQuat=[0, 0, 0, 1], Scale3D=[2, 2, 2]),
                Particles=dict(Template=GAME + FOLDER + name + '.uasset' if name else None, **more))


STEAM, SPARK = (GAME + FOLDER + n + '.uasset' for n in ('Steam_VFX', 'Spark_VFX'))
LEVEL = [placed('Vent_1', 'Steam_VFX', Farthest=3000.0, Parameters=[dict(Name='Size', Type='PSPT_Scalar', Scalar=2.0, Vector=None)]), placed('Vent_2', 'Steam_VFX'), placed('Wire', 'Spark_VFX'), placed('Off', 'Steam_VFX', bHidden=True),
         placed('Later', 'Steam_VFX', AutoActivate=False), placed('Empty', None)]


class ParticleTests(unittest.TestCase):
    def stage(self, components=LEVEL, exported=(STEAM, SPARK), levels=(ART, EXTRA, PLAY), code=0):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        out, calls = Path(temporary.name), []
        (out / 'census').mkdir()
        counts = dict(ParticleSystemComponent=len(components)) if components else {}
        document = dict(Schema='mapkit-census/1', Map=MAP, Levels=[dict(Package=p, StreamingClass='LevelStreamingAlwaysLoaded', ExportClasses=counts if p != ART else {}) for p in levels],
                        Meshes={GAME + 'Props/Ground.uasset': dict(Slots=[], Sections=[dict(MaterialIndex=0, NumTriangles=1)], Triangles=1)}, Components=[part('Ground', 'StaticMeshActor', 'Mesh', [0, 0, 0], GAME + 'Props/Ground', ART)])
        (out / 'census' / 'census.json').write_text(json.dumps(document))
        with mock.patch.object(mk_particles, 'run_native', native(components, exported, calls, code)):
            report = mk_particles.particles(out, MAP)
        return out, report, calls

    def test_what_runs_by_itself_is_placed_and_the_rest_is_counted(self):
        out, report, calls = self.stage()
        self.assertEqual((report['passed'], report['drawn'], report['systems'], report['left_out']), (report['total'], 3, 2, {'not shown': 1, 'started by something in the game': 1, 'without a system of the game files': 1}))
        self.assertEqual((calls[0]['levels'], calls[0]['classes'], calls[1]['roots']), ([EXTRA], ['ParticleSystemComponent'], [SPARK, STEAM]))  # what a gameplay level holds is started by the match
        made = json.loads((out / 'particles' / 'pack' / 'level-particles.json').read_text())
        first = made['placed'][0]
        self.assertEqual((made['schema'], made['codename'], first['system'], first['location'], first['scale'], first['farthest']), ('mvm-level-particles-1', 'Canyon', '/Game/' + FOLDER + 'Steam_VFX', [1, 2, 3], [2, 2, 2], 3000))
        self.assertEqual(first['parameters'], [dict(name='Size', type='PSPT_Scalar', scalar=2.0)])
        bundle = json.loads((out / 'particles' / 'pack' / 'native-vfx.json').read_text())
        self.assertEqual((bundle['schema'], sorted(bundle['particles'])), ('mvm-native-vfx-1', ['/Game/' + FOLDER + n for n in ('Spark_VFX', 'Steam_VFX')]))
        self.assertEqual(json.loads((out / 'particles' / 'pack' / 'manifest.json').read_text())['native-vfx.json'], sha256(out / 'particles' / 'pack' / 'native-vfx.json'))
        self.assertEqual(mk_objects.still_missing(dict(particles=6, water=2), out / 'none.json', out / 'none.json', out / 'particles' / 'verification.json'), dict(particles=2, water=2))

    def test_a_system_that_cannot_be_read_leaves_only_its_places_out(self):
        _, report, _ = self.stage(exported=(STEAM,))
        self.assertEqual((report['drawn'], report['left_out']['system that could not be read'], report['passed']), (2, 1, report['total']))

    def test_a_failed_export_says_so(self):
        with self.assertRaises(SystemExit):
            self.stage(code=1)

    def test_handoff_pins_every_file(self):
        out, _, _ = self.stage()
        handoff = json.loads((out / 'particles' / 'map-pack-layers.json').read_text())
        layers = package.validate_handoff(package.PassInputs(package.safe_path(out)), 'particles', 'mapkit-particle-layers/1', 'mapkit-particles-verification/1', MAP, handoff['scene_sha256'], set())
        self.assertEqual(layers['particles']['placed'], 3)

    def test_a_map_without_them_is_still_complete(self):
        _, report, calls = self.stage(components=[])
        self.assertEqual((report['passed'], report['drawn'], calls), (report['total'], 0, []))


if __name__ == '__main__':
    unittest.main()
