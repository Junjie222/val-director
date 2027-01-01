"""How the installed game itself draws a material of an ability: its own small shader, translated to the app's language, with every number and
picture it reads named (stdlib only).

A material can be drawn as sprites, as mesh particles, as trails and beams, or on a mesh of the actor itself. The second shader, which makes
the look, is always the game's. For the first three the app gives plain numbers for corners and particles, and the first shader is made to hand
them over (mk_shader.alone); a mesh of the actor uses the game's own first shader too, like the map's light sheets. A way with anything unknown
in it is left out with the reason, and the app draws that material from its parameters as before."""
import base64, hashlib, json, math, struct, sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'mapkit'))
from mk_shader import Unknown, alone, mark  # noqa: E402
from mk_surface_values import Steps, Values  # noqa: E402
from mk_surfaces import BLENDS, beside, drawing, fill_slots, measured, number, read_shader, texture_rows, wide  # noqa: E402
from effect_source import accepted, long_path, png_size, reference  # noqa: E402

SCHEMA = 'mvm-effect-looks-1'
WAYS = ('sprite', 'mesh', 'trail', 'plain')
KINDS = {**BLENDS, 'BLEND_Masked': 'solid', 'BLEND_Opaque': 'solid'}
ENDS = ('TA_Wrap', 'TA_Clamp', 'TA_Mirror')
MOST_PICTURES = 32
MOST_AROUND = 32 << 20  # bytes of one picture of six faces
# What the game's code sets on a material while an ability runs: a patch on the ground gets its middle and size, and the numbers of its particle.
# A particle that is a mark on the ground hands over its colour and its numbers the same way.
OPEN = {'DecalColor': 'c', 'PatchCenterAndRadius': 'p', 'DecalDynamicParameter': 'd'}
# And on the walls it builds: when it began to open or to go and how fast that runs along it, how much of it is there, whether it opens.
WALL = {'SpawnTime': 'w0', 'OpenDistancePerSecond': 'w1', 'Dissolve': 'w2', 'Global Dissolve': 'w2', 'IsOpening': 'w3'}


def nearest(facts):
    """Whether a picture is meant to show its own dots. `Filter` of older exports says so for every picture that has no setting: it is not read."""
    return str(facts.get('SetFilter') or '').endswith('TF_Nearest')


class Looks:
    """The looks of one bundle's materials: `rows` {material: look}, `programs` and `why` {material: {way: reason}}."""

    def __init__(self, source, files):
        self.s, self.files = source, files; self.rows, self.why, self.programs, self.at, self.read, self.made, self.walls, self.open = {}, {}, [], {}, {}, {}, set(), dict(OPEN)

    def chain(self, path):
        """(package, object, description) of the material and what it is made from, the material itself first."""
        rows, at = [], path
        while at and len(rows) < 16:
            data = self.s.main(at) if self.s.kind(at) == 'material' else None
            if data is None: raise Unknown('material that cannot be read')
            rows.append((at, data, self.s.description(at)))
            if data.get('Type') == 'Material': return rows
            at = self.s.name(reference((data.get('Properties') or {}).get('Parent')) or '')
        raise Unknown('material without its base')

    @staticmethod
    def merged(chain):
        """({parameter: [numbers]}, {parameter: picture package}) with what the material itself sets last."""
        numbers, pictures = {}, {}
        for _, data, _ in reversed(chain):
            own = data.get('Properties') or {}; switches = (own.get('StaticParametersRuntime') or own.get('StaticParameters') or {}).get('StaticSwitchParameters') or []
            for rows, key in ((own.get('ScalarParameterValues') or [], 'ParameterValue'), (own.get('VectorParameterValues') or [], 'ParameterValue'), ([s for s in switches if s.get('bOverride')], 'Value')):
                for p in rows:
                    if str(p['ParameterInfo'].get('Association', 'GlobalParameter')).rsplit(':', 1)[-1] == 'GlobalParameter': numbers[p['ParameterInfo']['Name'].lower()] = number(p[key])
            for p in own.get('TextureParameterValues') or []:
                found = reference(p.get('ParameterValue'))
                if found: pictures[p['ParameterInfo']['Name'].lower()] = found  # an empty one keeps what the parent has
        return numbers, pictures

    def shared(self, uniform, base):
        """The rows of each set of numbers the material shares with others: its single numbers four to a row, then its colours."""
        infos = {i.get('StateId'): self.s.name(reference(i.get('ParameterCollection')) or '') for i in (base.get('CachedExpressionData') or {}).get('ParameterCollectionInfos') or []}; sets = []
        for state in uniform.get('ParameterCollections') or []:
            own = (self.s.main(infos.get(state)) or {}).get('Properties') if infos.get(state) else None
            if own is None: sets.append(None); continue  # only a shader that reads them has to do without
            single = [float(p.get('DefaultValue') or 0) for p in own.get('ScalarParameters') or []]; single += [0.] * (-len(single) % 4)
            sets.append([single[i:i + 4] for i in range(0, len(single), 4)] + [[float((p.get('DefaultValue') or {}).get(k, 0)) for k in 'RGBA'] for p in own.get('VectorParameters') or []])
        return sets

    def program(self, way, names, first=None, shared=()):
        """One translated program: its files, buffers and slots; the same for every material that shares the compiled one. `first` names the
        game's own first shader when the material moves its corners or makes its texture coordinates there."""
        key = (way, names['Pixel'], first)
        if key not in self.read:
            def make(text):
                if way == 'decal': return (*mark(text), None)
                own = beside(vertex, way, shared) if first else None
                return (*alone(text, way, own), own)
            try: vertex = self.s.shader(first) if first else None; self.read[key] = read_shader(dict(Pixel=self.s.shader(names['Pixel']), Vertex=vertex), make, lit=True, shared=shared)
            except Unknown as error: self.read[key] = error
        if isinstance(self.read[key], Unknown): raise self.read[key]
        return self.read[key]

    def picture(self, path, forced, around=False):
        if around: return self.around(path)
        path = self.s.name(path); file = self.s.file(path, '.png') if path else None; facts = self.s.facts(path) or {}
        if file is None: raise Unknown('picture that cannot be exported')
        if why := accepted(file): raise Unknown(why)
        if wide(facts.get('Format'), facts.get('Compression')):
            file = self.s.file(path, '.dds')  # the ordinary picture file has lost the light; the one kept as the game has it has not
            if file is None: raise Unknown('picture with a wide range of light')
            if long_path(file).stat().st_size > MOST_AROUND: raise Unknown('picture larger than the program accepts')
        ends = [str(facts.get(k) or 'TA_Wrap').rsplit(':', 1)[-1] for k in ('AddressX', 'AddressY')]
        if any(e not in ENDS for e in ends): raise Unknown('edge of a picture')
        if forced: ends = ['TA_Clamp' if forced == 'clamp' else 'TA_Wrap'] * 2
        return dict(file=self.files.add(file, 'textures'), srgb=bool(facts.get('SRGB', True)), across=ends[0][3:].lower(), down=ends[1][3:].lower(), nearest=nearest(facts))

    def around(self, path):
        """A picture of six faces, as the game keeps it."""
        path = self.s.name(path); file = self.s.file(path, '.dds') if path else None; facts = self.s.facts(path) or {}
        if file is None or not facts.get('Cube'): raise Unknown('round picture that cannot be exported')
        if file.stat().st_size > MOST_AROUND: raise Unknown('round picture larger than the program accepts')
        return dict(file=self.files.add(file, 'textures'), srgb=bool(facts.get('SRGB', True)), across='clamp', down='clamp', nearest=nearest(facts), around=True)

    def look(self, path, blend, clip, two_sided):
        chain = self.chain(path); kind = str(blend).rsplit(':', 1)[-1]; ground = self.ground(chain)
        if ground: kind = ground
        if kind not in KINDS: raise Unknown('mixing ' + kind)
        drawn = drawing([about for _, _, about in chain])['Drawn']
        numbers, chosen = self.merged(chain); uniform, base = drawn['Values'], chain[-1][1]; known = [reference(t) for t in (base.get('CachedExpressionData') or {}).get('ReferencedTextures') or []]
        ways, why, pictures, needed = {}, {}, [], 0
        for way in WAYS:
            kept = 'decal' if ground and way == 'mesh' else way  # a mark's box is a mesh to the particle system, but has its own shader
            if kept not in drawn['Ways']: continue
            try:
                program = self.program(kept, drawn['Ways'][kept], None if kept == 'decal' else self.moved(way, drawn['Ways'][way], base), self.shared(uniform, base)); places = {}; around = {s['name'] for s in program['slots'] if s['kind'] == 'around'}
                for slot, (package, forced) in fill_slots(program['slots'], uniform, chosen, known).items():
                    entry = self.picture(package, forced, slot in around)
                    if entry not in pictures: pictures.append(entry)
                    places[slot] = pictures.index(entry)
                if len(set(places.values())) > MOST_PICTURES: raise Unknown('number of pictures')
                slots = [dict(name=s['name'], kind=s['kind'], dimensions=s['dimensions'], **(dict(picture=places[s['name']]) if s['name'] in places else {})) for s in program['slots']]
                needed = max([needed, *(4 * b['rows'] for b in program['buffers'] if b['kind'] == 'material')]); ways[way] = self.place(way, program, slots)
            except Unknown as error: why[way] = str(error)
        if not ways: self.why[path] = why; return None

        def size(i):
            package = measured(uniform, chosen, known, i); at = self.s.name(package) if package else None; file = self.s.file(at, '.png') if at else None
            if file is None and at and (side := (self.s.facts(at) or {}).get('Side')): return side, side  # six faces
            return png_size(file) if file else None
        values = Values(uniform, numbers, size).buffer()
        if len(values) < needed or not all(math.isfinite(v) and abs(v) < 3e38 for v in values): raise Unknown('size of its values')
        if why: self.why[path] = why
        self.made[path] = (uniform, numbers, size); opened = self.opened(uniform, numbers, size, path)
        return dict(ways=ways, blend=KINDS[kind], clip=clip if kind == 'BLEND_Masked' else None, two_sided=bool(two_sided), hidden_by_solid=not (base.get('Properties') or {}).get('bDisableDepthTest'), **(dict(ground=True) if ground else {}),
                    values=base64.b64encode(struct.pack('<%df' % len(values), *values)).decode(), pictures=pictures, **(dict(open=opened) if opened else {}))

    @staticmethod
    def ground(chain):
        """How it mixes when it is a mark on the ground, else None; that is a setting of its own, by its cover unless it says otherwise."""
        def last(name): return next((str(v).rsplit(':', 1)[-1] for v in ((data.get('Properties') or {}).get(name) for _, data, _ in chain) if v), None)
        if last('MaterialDomain') != 'MD_DeferredDecal': return None
        if (mixing := last('DecalBlendMode')) == 'DBM_AlphaComposite': return 'BLEND_AlphaComposite'
        if mixing not in (None, 'DBM_Translucent', 'DBM_Unlit'): raise Unknown('mixing ' + mixing)
        return 'BLEND_Translucent'

    def opened(self, uniform, numbers, size, path):
        """How the numbers follow from what the code sets, {place: steps}; empty when nothing is set or a step is not known."""
        names = WALL if path in self.walls else self.open
        if not {name.lower() for name in names}.intersection(self.colours(uniform)): return {}
        try: return {str(at): steps for at, steps in Steps(uniform, numbers, size, names).open_numbers().items()}
        except Unknown: return {}

    def moved(self, way, names, base):
        """The game's first shader for a material that does something there itself, else None."""
        own, coordinates = names.get('Own'), bool((base.get('Properties') or {}).get('NumCustomizedUVs'))
        if way == 'plain' and names.get('Vertex'):  # it reads the material's numbers, the one buffer the game's list leaves without a name
            first = self.s.shader(names['Vertex']); own = bool(set(first['Slots']) - {b['Slot'] for b in first['Buffers']})
        if way == 'trail' and not own and names.get('Vertex') and '// PACKED_TEXCOORDS         1 ' in self.s.shader(names['Pixel'])['Text']: return names['Vertex']  # more coordinates than a trail has
        if not own and not coordinates: return None
        if not names.get('Vertex'): raise Unknown('corners it moves itself' if own else 'its own texture coordinates')
        return names['Vertex']

    def place(self, way, program, slots):
        """The program's place in the list."""
        texts = [self.files.text(program[k], 'shaders', ending) for k, ending in (('vertex', '.vert'), ('pixel', '.frag'))]
        entry = dict(way=way, vertex=texts[0], pixel=texts[1], moves=program['moves'], buffers=program['buffers'], slots=slots); key = json.dumps(entry, sort_keys=True)
        if key not in self.at: self.at[key] = len(self.programs); self.programs.append(entry)
        return self.at[key]

    def add(self, path, material):
        """Looks at one material of the bundle; what cannot be drawn the game's way is named."""
        try:
            row = self.look(path, material['blend'], material['clip'], material['two_sided'])
            if row: self.rows[path] = row
        except (Unknown, KeyError, TypeError, ValueError, IndexError, OSError, OverflowError, struct.error) as error:
            self.why[path] = {'': str(error) if isinstance(error, Unknown) else 'material that cannot be read: ' + type(error).__name__}

    def tint(self, path, parameter, colour):
        """The numbers of a material when a particle system sets one of its colours, for friends or for the other team."""
        if path not in self.made: return
        uniform, numbers, size = self.made[path]; name = parameter.lower(); row = self.rows[path]
        if name not in numbers and name not in self.colours(uniform) or any(v['parameter'] == parameter and v['colour'] == colour[:3] for v in row.get('variants', [])): return
        try: values = Values(uniform, {**numbers, name: colour}, size).buffer()
        except (Unknown, KeyError, TypeError, ValueError, IndexError, OverflowError): return
        if not all(math.isfinite(v) and abs(v) < 3e38 for v in values): return
        opened = self.opened(uniform, {**numbers, name: colour}, size, path)
        row.setdefault('variants', []).append(dict(parameter=parameter, colour=colour[:3], values=base64.b64encode(struct.pack('<%df' % len(values), *values)).decode(), **(dict(open=opened) if opened != row.get('open', {}) else {})))

    @staticmethod
    def colours(uniform): return [p['ParameterInfo']['Name'].lower() for p in uniform.get('UniformNumericParameters') or [] if p.get('ParameterInfo')]

    def teams(self, particles, meshes=None):
        """Every colour the team modules of these particle systems give a material that has a look."""
        for system in particles.values():
            for emitter in system.get('emitters') or []:
                own = [m.get('properties') or {} for m in emitter.get('modules') or [] if str(m.get('type')).startswith('ParticleModuleTeamColor')]
                if not own: continue
                required = (emitter.get('required') or {}).get('properties') or {}; paths = {emitter.get('material'), self.s.name(reference(required.get('Material')) or ''), *(system.get('named_slots') or {}).values()}
                typedata = emitter.get('typedata') or {}
                if typedata.get('type') == 'ParticleModuleTypeDataMesh':
                    paths.update(self.s.name(reference(m) or '') for module in emitter.get('modules') or [] for m in (module.get('properties') or {}).get('MeshMaterials') or [])
                    paths.update((((meshes or {}).get(self.s.name(reference((typedata.get('properties') or {}).get('Mesh')) or '')) or {}).get('slots')) or [])
                for p in own:
                    for key in ('BaseColor', 'DefaultEnemyColor'):
                        c = p.get(key) or {}
                        for path in paths: self.tint(path, p.get('MaterialParameter') or 'TeamColor', [float(c.get(k, 1)) for k in 'RGBA'])

    def document(self): return dict(schema=SCHEMA, programs=self.programs, materials=self.rows, left_out=self.why)
