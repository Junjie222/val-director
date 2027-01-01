"""Read-only view of one or more EffectAssetExport folders: the objects of a package, references between them, and the exported
pictures, meshes and clips. Nothing is interpreted here."""
import json, re, struct, sys
from collections import OrderedDict
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'mapkit'))
from mk_common import log, long_path  # noqa: E402

CONTENT = 'ShooterGame/Content/'
MAX_PICTURE, MAX_SIDE, MAX_MESH = 32 << 20, 4096, 64 << 20  # what the program accepts


def package_of(path):
    """'/Game/A/B.12', '/Game/A/B.B' or '/Game/A/B' -> '/Game/A/B'; None for nothing."""
    if not path: return None
    path = path.split("'")[0].split(':')[0]; last = path.rsplit('/', 1)[-1]
    return path[:len(path) - len(last)] + last.split('.')[0]


def game_path(file):  # the reader's package file name -> the game's own name for it
    path = file[:-7] if file.lower().endswith('.uasset') else file
    return '/Game/' + path[len(CONTENT):] if path.startswith(CONTENT) else '/Engine/' + path[len('Engine/Content/'):] if path.startswith('Engine/Content/') else path


def package_file(path):  # and back
    path = package_of(path)
    return (CONTENT + path[6:] if path.startswith('/Game/') else 'Engine/Content/' + path[8:] if path.startswith('/Engine/') else path) + '.uasset'


def leaf(path): return package_of(path).rsplit('/', 1)[-1]


def inner_name(name):
    """"ParticleSpriteEmitter'Pkg:ParticleSpriteEmitter_1'" -> 'ParticleSpriteEmitter_1'."""
    m = re.search(r"'(?:[^':]*[:.])?([^':]+)'$", name or '')
    return m.group(1) if m else None


def reference(value, *classes):
    """The package an object reference names, when it is one (and of one of these classes); None otherwise."""
    if not isinstance(value, dict): return None
    if isinstance(value.get('ObjectPath'), str) and (not classes or (value.get('ObjectName') or '').split("'")[0] in classes): return package_of(value['ObjectPath'])
    if not classes and isinstance(value.get('AssetPathName'), str) and value['AssetPathName'] not in ('', 'None'): return package_of(value['AssetPathName'])
    return None


class Source:
    def __init__(self, folders, keep=96):
        self.keep = keep; self.cache = OrderedDict(); self.rows = {}; self.classes = []; self.unreadable = []; self.names = {}; self.enums = {}
        self.folders = [Path(folder) for folder in folders]
        for folder in self.folders:
            results = json.loads(long_path(folder / 'export-results.json').read_text(encoding='utf-8'))
            if results.get('Schema') != 'mvm-effect-export-1' or results.get('Failed'): raise ValueError('This is not a finished effect export: ' + folder.name)
            self.classes += [x for x in results['Classes'] if x not in self.classes]; self.unreadable += results.get('Unreadable') or []; self.enums.update(results.get('Enums') or {})
            for row in results['Packages']:
                name = row['Package']
                if name not in self.rows or (self.rows[name][1].get('Error') and not row.get('Error')): self.rows[name] = (folder, row)
        for name in self.rows: self.names.setdefault(name.lower(), name)

    def name(self, path):
        """The package's own spelling: objects and packages differ in letter case in places."""
        path = package_of(path)
        return None if not path else path if path in self.rows else self.names.get(path.lower(), path)

    def row(self, path): return self.rows.get(self.name(path), (None, {}))[1]
    def has(self, path): return bool(self.row(path).get('File'))
    def error(self, path): return self.row(path).get('Error') or ('' if self.has(path) else 'not in the export')
    def kind(self, path): return self.row(path).get('Kind') or ''

    def document(self, path):
        name = self.name(path)
        if not self.has(name): return None
        if name in self.cache: self.cache.move_to_end(name); return self.cache[name]
        folder, row = self.rows[name]; doc = json.loads(long_path(folder / row['File']).read_text(encoding='utf-8'))
        doc['ByName'] = {}
        for item in doc['Objects']: doc['ByName'].setdefault(item['Name'], item)
        self.cache[name] = doc
        while len(self.cache) > self.keep: self.cache.popitem(last=False)
        return doc

    def objects(self, path): return (self.document(path) or {}).get('Objects', [])
    def shader(self, name):
        """One compiled program an export wrote (shaders/<hash>.json)."""
        for folder in self.folders:
            if (found := long_path(folder / name)).is_file(): return json.loads(found.read_text(encoding='utf-8'))
        raise ValueError('a shader is not in the export: ' + name)

    def uses(self, path):
        """[(class, package)] of the assets a class's own list of used assets names. An export made before these lists were read has none."""
        return [(row['Class'], self.name(row['Package'])) for row in (self.document(path) or {}).get('Uses') or []]

    def facts(self, path): return (self.document(path) or {}).get('Facts')
    def description(self, path): return (self.document(path) or {}).get('Description') or {}

    def named(self, path, name):
        item = (self.document(path) or {'ByName': {}})['ByName'].get(name)
        return item.get('Data', {}) if item else None

    def resolve(self, path, ref):
        """The object a reference inside this package names: by number, otherwise by name."""
        found = (ref or {}).get('ObjectPath') or ''; m = re.fullmatch(r'(.+)\.(\d+)', found); name = self.name(path)
        if m and self.name(m.group(1)) == name:
            items = self.objects(name); at = int(m.group(2))
            if at < len(items): return items[at].get('Data', {})
        return self.named(name, inner_name((ref or {}).get('ObjectName')))

    def main(self, path):
        """The object a package is about: the one with the package's name, its class defaults otherwise."""
        doc = self.document(path)
        if doc is None: return None
        stem = leaf(path); names = doc['ByName']
        for candidate in (stem, f'Default__{stem}_C', stem + '_C'):
            if candidate in names: return names[candidate].get('Data', {})
        return next((item.get('Data', {}) for key, item in names.items() if key.lower() == stem.lower()), None)

    def defaults(self, path):
        """The class defaults as the package states them (only what differs from the parent). A component that kept its own class's
        default name can stand before them in the package."""
        found = [item for item in self.objects(path) if item['Name'].startswith('Default__')]; own = f'default__{leaf(path)}_c'.lower()
        return (next((item for item in found if item['Name'].lower() == own), found[0]).get('Data', {}).get('Properties') or {}) if found else {}

    def class_object(self, path):
        doc = self.document(path)
        if doc is None: return {}
        found = doc['ByName'].get(leaf(path) + '_C') or next((item for item in doc['Objects'] if item['Type'] == 'BlueprintGeneratedClass'), None)
        return (found or {}).get('Data', {})

    def parent(self, path):
        data = self.class_object(path); return reference(data.get('Super') or data.get('SuperStruct'))

    def chain(self, path):
        """The class and its blueprint parents, nearest first."""
        found = []; at = self.name(path)
        while at and at.startswith('/Game/') and at not in found and len(found) < 24 and self.has(at): found.append(at); at = self.name(self.parent(at))
        return found

    def native_class(self, path):
        chain = self.chain(path)
        if not chain: return None
        data = self.class_object(chain[-1]); value = data.get('Super') or data.get('SuperStruct') or {}
        return inner_name(value.get('ObjectName')) or None

    def file(self, path, suffix):
        name = self.name(path); folder, row = self.rows.get(name, (None, {}))
        found = next((f for f in row.get('Files') or [] if f.lower().endswith(suffix)), None)
        return folder / found if found else None

    def clip(self, path):
        """(facts, file) of an exported animation sequence, or None."""
        facts = self.facts(path) if self.kind(path) == 'animation' else None
        return (facts, self.rows[self.name(path)][0] / facts['Frames']) if facts and facts.get('Frames') else None


def png_size(path):
    with long_path(path).open('rb') as stream: head = stream.read(24)
    return struct.unpack('>II', head[16:24]) if head[:8] == b'\x89PNG\r\n\x1a\n' and len(head) == 24 else None


def accepted(path):
    """Why the program would refuse this file, or None."""
    size = long_path(path).stat().st_size
    if Path(path).suffix.lower() == '.glb': return None if size <= MAX_MESH else 'the mesh is larger than the program accepts'
    side = png_size(path)
    return 'the picture is not readable' if side is None else 'the picture is larger than the program accepts' if size > MAX_PICTURE or max(side) > MAX_SIDE else None


def main():
    if len(sys.argv) != 3: raise SystemExit('usage: effect_source.py EXPORT_FOLDER PACKAGE')
    source = Source([sys.argv[1]]); print(json.dumps(source.document(sys.argv[2]), indent=1)); log('read', leaf(sys.argv[2]))


if __name__ == '__main__': main()
