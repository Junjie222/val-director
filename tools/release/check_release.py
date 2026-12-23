"""Check, list and zip an unpacked release folder of Valorant Director.

check  refuses everything that does not belong in a download: game files and data made from them, replays, pictures,
       sound, local paths, personal names, e-mail addresses and keys. Every file must be of a kind that is known here.
zip    runs the check, writes release-files.json (size and SHA-256 of every file) and packs the folder. The same input
       always gives the same zip.

Standard library only, so the Python inside the release can run it. It reads files; it changes nothing outside its outputs.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import zipfile

LIST = 'release-files.json'
SCHEMA = 'valorant-director-release-1'
# Files the app cannot do without. The look shaders are easy to lose in a build, so they are named.
REQUIRED = ('Valorant-Director.exe', 'Valorant-Director.dll', 'START-HERE.txt', 'LICENSE', 'THIRD_PARTY_NOTICES.md',
            'looks/cel-ink.glsl', 'replay-tools/preparation-tools.json', 'replay-tools/python/LICENSE.txt',
            'map-tools/dotnet/LICENSE.txt', 'map-tools/dotnet/ThirdPartyNotices.txt')
KINDS = {'.exe', '.dll', '.json', '.py', '.ps1', '.txt', '.md', '.glsl', '.cat', '.pyd', '._pth', '.xml', '.version', ''}
GAME = {'.vrf', '.pak', '.ucas', '.utoc', '.sig', '.glb', '.gltf', '.wem', '.bnk', '.uasset', '.umap', '.uexp', '.ubulk', '.usmap',
        '.psk', '.psa', '.pskx', '.ush', '.upk', '.bin', '.dds', '.png', '.jpg', '.jpeg', '.tga', '.exr', '.hdr', '.wav', '.ogg', '.mp3',
        '.mp4', '.gz', '.mvmproject', '.mvmcine', '.mvmshot'}
SECRET = {'.pem', '.pfx', '.key', '.p12', '.env', '.pdb'}
# Data the app reads next to itself on a development PC. None of it can be shipped.
DATA_FOLDERS = re.compile(r'(^|/)(source-[^/]+|packs|playback-data|diagnostic-fixtures|prepared-[^/]+|media|play|scenes|workspace)/', re.I)
# A pack is a set of JSON files, so data files need a name that is known here.
JSON_NAMES = re.compile(r'(^|/)([^/]+\.(deps|runtimeconfig)\.json|preparation-tools\.json|dependencies\.json|release-files\.json)$|^map-tools/tested/[^/]+\.json$')
MAGIC = ((b'glTF', 'a GLB scene'), (b'-==--==--==--==-', 'a game archive index'), (b'\x89PNG', 'a picture'), (b'\xff\xd8\xff', 'a picture'),
         (b'DDS ', 'a picture'), (b'RIFF', 'a sound'), (b'OggS', 'a sound'), (b'BKHD', 'a sound bank'), (b'\xc4\x30', 'game type mappings'),
         (b'\xc1\x83\x2a\x9e', 'a game asset'), (b'\xdd\xef\xf4\x43', 'a replay'), (b'\x7f\xe2\xa2\x1c', 'a replay'), (b'\x1f\x8b\x08', 'packed data'))
PAK_FOOTER = b'\xe1\x12\x6f\x5a'
# Program files of other projects, copied as they came. They are only searched for archive keys and for the names given on the command line.
VENDOR = re.compile(r'^(map-tools/dotnet/|map-tools/dependencies/|map-tools/python/|replay-tools/python/|runtimes/)|(^|/)licenses/|^THIRD_PARTY_NOTICES\.md$|(^|/)(LICENSE(\.txt)?|OozSharp\.dll|NAudio\.Core\.dll|OggVorbisEncoder\.dll|(Microsoft|System|OpenTK|SharpGLTF|GLWpfControl|glfw)[^/]*)$|^(map-tools/)?THIRD_PARTY_NOTICES\.md$')
USER_PATH = re.compile(r'(?:[A-Za-z]:|/mnt/[a-z]|/[a-z])[\\/]{1,2}Users[\\/]{1,2}(?!Public\b|<|%|\.\.\.|\{)[^\\/\s"\'<>|:*?]+', re.I)
EMAIL = re.compile(r'\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b')
SECRETS = ((re.compile(r'-----BEGIN [A-Z ]*PRIVATE KEY-----'), 'a private key'),
           (re.compile(r'\b(?:ghp|gho|ghs|github_pat)_[A-Za-z0-9_]{20,}'), 'an access token'), (re.compile(r'\bRGAPI-[0-9a-f-]{30,}', re.I), 'an access token'),
           (re.compile(r'\bAKIA[0-9A-Z]{16}\b'), 'an access token'))
# The same key in a program file, as plain and as two-byte text.
ARCHIVE_KEY = re.compile(rb'0x[0-9A-Fa-f]{64}(?![0-9A-Fa-f])|0\x00x\x00(?:[0-9A-Fa-f]\x00){64}(?![0-9A-Fa-f]\x00)')
RIOT_ID = re.compile(r'(?<![\w/#&.])[^\W\d_][\w .]{2,15}#[A-Za-z0-9]{3,5}(?![\w-])')
TEXT = {'.json', '.py', '.ps1', '.txt', '.md', '.glsl', ''}


def sha256(path):
    digest = hashlib.sha256()
    with open(path, 'rb') as stream:
        for block in iter(lambda: stream.read(1 << 20), b''):
            digest.update(block)
    return digest.hexdigest()


def files_of(root):
    root = Path(root)
    found = []
    for path in root.rglob('*'):
        if path.is_symlink() or getattr(path.lstat(), 'st_file_attributes', 0) & 0x400:
            raise ValueError('links do not belong in a release: ' + path.relative_to(root).as_posix())
        if path.is_file():
            found.append((path.relative_to(root).as_posix(), path))
    return sorted(found)


def strings_of(data):
    """The text a program file holds: single-byte and two-byte runs, the way .NET and Windows store them."""
    single = '\n'.join(m.group().decode('ascii') for m in re.finditer(rb'[\x20-\x7e]{6,}', data))
    # .NET keeps literals back to back with a length byte between them, at any alignment.
    wide = '\n'.join(m.group().decode('utf-16-le') for m in re.finditer(rb'(?:[\x20-\x7e]\x00){6,}', data))
    return single + '\n' + wide


def word_forms(word):
    """How a word or a path can be written inside a file."""
    forms = {word, word.replace('\\', '/'), word.replace('\\', '\\\\')}
    return [form.lower().encode(code) for form in forms for code in ('utf-8', 'utf-16-le')]


def check(root, private=()):
    problems = []
    entries = files_of(root)
    names = {rel for rel, _ in entries}
    lower = {}
    for rel in names:
        if rel.lower() in lower:
            problems.append(f'{rel}: two files with this name')
        lower[rel.lower()] = rel
        if len(rel) > 150:
            problems.append(f'{rel}: the path is too long to unpack in an ordinary folder')
        if not rel.isascii():
            problems.append(f'{rel}: the name is not plain ASCII')
    problems += [f'{name}: missing' for name in REQUIRED if name not in names]
    private = [(word, word_forms(word)) for word in private if len(word.strip()) >= 3]
    for rel, path in entries:
        kind = '._pth' if rel.endswith('._pth') else path.suffix.lower()
        if kind in GAME:
            problems.append(f'{rel}: {kind} files are game data, media or projects')
            continue
        if kind in SECRET:
            problems.append(f'{rel}: {kind} files are private')
            continue
        if DATA_FOLDERS.search(rel):
            problems.append(f'{rel}: this folder holds local data')
            continue
        if kind == '.zip' and rel.rsplit('/', 1)[-1] == 'python312.zip':
            continue
        if kind not in KINDS and not re.fullmatch(r'map-tools/dependencies/licenses/[^/]+/CHANGES\.patch', rel):
            problems.append(f'{rel}: files of this kind are not expected')
            continue
        if kind == '.json' and not JSON_NAMES.search(rel) and not VENDOR.search(rel):
            problems.append(f'{rel}: data file with an unknown name')
        data = path.read_bytes()
        for magic, what in MAGIC:
            if data.startswith(magic):
                problems.append(f'{rel}: the content is {what}')
        if PAK_FOOTER in data[-256:]:
            problems.append(f'{rel}: the content is a game archive')
        folded = data.lower()
        for word, forms in private:
            if any(form in folded for form in forms):
                problems.append(f'{rel}: contains a private word ({word[:2]}…)')
        if ARCHIVE_KEY.search(data):
            problems.append(f'{rel}: contains an archive key')
        if VENDOR.search(rel):
            continue
        text = data.decode('utf-8', 'replace') if kind in TEXT else strings_of(data)
        for match in USER_PATH.finditer(text):
            problems.append(f'{rel}: local path {match.group()}')
        for match in EMAIL.finditer(text):
            if not match.group().lower().endswith('@users.noreply.github.com'):
                problems.append(f'{rel}: e-mail address')
        for pattern, what in SECRETS:
            if pattern.search(text):
                problems.append(f'{rel}: contains {what}')
        if kind in TEXT:
            for match in RIOT_ID.finditer(text):
                problems.append(f'{rel}: looks like a player name ({match.group()})')
    return problems


def listing(root, version, revision):
    rows = [{'path': rel, 'bytes': path.stat().st_size, 'sha256': sha256(path)} for rel, path in files_of(root) if rel != LIST]
    return {'schema': SCHEMA, 'version': version, 'source_revision': revision, 'files': rows}


def pack(root, out, top, version, revision, private=()):
    root = Path(root)
    out = Path(out)
    if out.exists():
        raise ValueError('the zip must be new: ' + str(out))
    if (root / LIST).exists():
        raise ValueError(LIST + ' already exists')
    problems = check(root, private)
    if problems:
        return problems, None
    (root / LIST).write_text(json.dumps(listing(root, version, revision), indent=1) + '\n', encoding='utf-8', newline='\n')
    partial = out.with_name(out.name + '.partial')
    with zipfile.ZipFile(partial, 'x', zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for rel, path in files_of(root):
            info = zipfile.ZipInfo(top + '/' + rel, (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.create_system = 0
            with path.open('rb') as source, archive.open(info, 'w') as target:
                for block in iter(lambda: source.read(1 << 20), b''):
                    target.write(block)
    verify(partial, top)
    os.rename(partial, out)
    return [], sha256(out)


def verify(path, top):
    """Read the finished zip back and compare it with the list inside it."""
    with zipfile.ZipFile(path) as archive:
        names = [info.filename for info in archive.infolist()]
        record = json.loads(archive.read(f'{top}/{LIST}'))
        if sorted(names) != sorted([f'{top}/{row["path"]}' for row in record['files']] + [f'{top}/{LIST}']):
            raise ValueError('the zip and its list name different files')
        for row in record['files']:
            digest = hashlib.sha256()
            with archive.open(f'{top}/{row["path"]}') as stream:
                for block in iter(lambda: stream.read(1 << 20), b''):
                    digest.update(block)
            if digest.hexdigest() != row['sha256']:
                raise ValueError('the zip holds other content than its list: ' + row['path'])


def main(arguments=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('command', choices=('check', 'zip'))
    parser.add_argument('folder')
    parser.add_argument('--out')
    parser.add_argument('--top', default='Valorant Director')
    parser.add_argument('--version', default='')
    parser.add_argument('--revision', default='')
    parser.add_argument('--private', action='append', default=[], help='a word that must not appear in any file; can be repeated')
    parser.add_argument('--private-file', help='text file with one such word per line; keep it outside the repository')
    options = parser.parse_args(arguments)
    private = list(options.private)
    if options.private_file:
        private += [line.strip() for line in Path(options.private_file).read_text(encoding='utf-8-sig').splitlines() if line.strip()]
    digest = None
    if options.command == 'check':
        problems = check(options.folder, private)
    else:
        if not options.out:
            parser.error('zip needs --out')
        problems, digest = pack(options.folder, options.out, options.top, options.version, options.revision, private)
    if hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8')
    for problem in problems:
        print('refused: ' + problem)
    if problems:
        print(f'{len(problems)} problems; nothing was packed.')
        return 1
    print(json.dumps({'checked': len(files_of(options.folder)), 'zip': options.out, 'sha256': digest}))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
