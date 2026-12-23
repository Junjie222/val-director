"""Reads a Wwise sound bank of format 145: which recorded sounds an event plays, with their level, pitch, delay and random choices.

Only the parts that decide that are kept. Every object must end exactly where the bank says it ends; a bank of another format, or an
object laid out differently, is refused by name instead of being guessed at. It holds no game data and does not decode any sound."""
import struct

VERSION = 145
SOUND, ACTION, EVENT, RANDOM, SWITCH, MIXER, BUS, LAYER, SIDE_BUS = 2, 3, 4, 5, 6, 7, 8, 9, 18
PLAY = 0x04
VOLUME, PITCH, BUS_VOLUME, MAKE_UP, ACTION_DELAY, OUTPUT, LOOP, INITIAL_DELAY = 0x00, 0x02, 0x05, 0x06, 0x0F, 0x18, 0x3A, 0x3B


class BankError(ValueError): pass


def name_id(name):
    """The id Wwise gives a name (32-bit FNV-1 of the lower-case name)."""
    value = 2166136261
    for byte in name.lower().encode(): value = (value * 16777619 & 0xFFFFFFFF) ^ byte
    return value


class Reader:
    def __init__(self, data, at, end): self.data, self.at, self.end = data, at, end

    def take(self, layout):
        size = struct.calcsize('<' + layout)
        if self.at + size > self.end: raise BankError('An object in the sound bank is cut off.')
        values = struct.unpack_from('<' + layout, self.data, self.at); self.at += size
        return values[0] if len(values) == 1 else values

    def skip(self, size):
        if size < 0 or self.at + size > self.end: raise BankError('An object in the sound bank is cut off.')
        self.at += size

    def number(self):
        """A count in 7-bit steps, highest first."""
        value = 0
        for _ in range(5):
            byte = self.take('B'); value = value << 7 | byte & 0x7F
            if byte < 0x80: return value
        raise BankError('A count in the sound bank is not valid.')

    def count(self, value, size):
        if value * size > self.end - self.at: raise BankError('A list in the sound bank is longer than its object.')
        return value


def bundle(r):
    """Set values, then ranges (lowest, highest) by property id. Values stay raw 4-byte words."""
    ids = r.take(f'{r.take("B")}s'); values = {key: r.take('4s') for key in ids}
    ids = r.take(f'{r.take("B")}s'); ranges = {key: (r.take('4s'), r.take('4s')) for key in ids}
    return values, ranges


def real(word): return struct.unpack('<f', word)[0]
def whole(word): return struct.unpack('<i', word)[0]


def curves(r):
    """Values driven by a game parameter: (parameter id, property id, scaling, points)."""
    found = []
    for _ in range(r.take('H')):
        parameter, _, _ = r.take('IBB'); target = r.number(); _, scaling, size = r.take('IBH')
        found.append((parameter, target, scaling, [r.take('ffI') for _ in range(r.count(size, 12))]))
    return found


def node(r):
    """The settings every playing object has. Returns its parent, its own values and ranges, and its curves."""
    _, effects = r.take('BB')
    if effects: r.skip(1 + effects * 7)
    _, effects = r.take('BB'); r.skip(effects * 6)
    r.skip(1)
    out, parent = r.take('II'); r.skip(1)
    values, ranges = bundle(r)
    position = r.take('B')
    if position & 1:
        if position & 2: r.skip(1)
        if position >> 5 & 3:
            r.skip(5); r.skip(r.count(r.take('I'), 16) * 16)
            paths = r.take('I'); r.skip(r.count(paths, 20) * 20)
    if r.take('B') & 8: r.skip(16)
    r.skip(4)
    r.skip(6)
    for _ in range(r.number()): r.number(); r.skip(2)
    for _ in range(r.number()):
        r.skip(5); r.skip(r.count(r.number(), 8) * 8)
    return {'parent': parent, 'bus': out, 'values': values, 'ranges': ranges, 'curves': curves(r)}


def children(r): return [r.take("I") for _ in range(r.count(r.take("I"), 4))]


def sound(r):
    plugin, stream, media, size, bits = r.take('IBIIB')
    if plugin & 0xF == 2: r.skip(r.take('I'))
    return {'plugin': plugin, 'stream': stream, 'media': media, 'size': size, 'language': bool(bits & 1), **node(r)}


def action(r):
    kind, target = r.take('HI'); r.skip(1); values, ranges = bundle(r)
    found = {'kind': kind >> 8, 'target': target, 'values': values, 'ranges': ranges}
    if kind >> 8 != PLAY: r.at = r.end; return found
    r.skip(1); found['bank'] = r.take('I'); r.skip(r.end - r.at if r.end - r.at == 4 else 0)
    return found


def container(r):
    found = node(r); loops, _, _ = r.take('HHH'); r.skip(12); r.skip(2)
    _, _, mode, _ = r.take('BBBB'); found |= {'sequence': mode == 1, 'loops': loops, 'children': children(r)}
    found['playlist'] = [r.take('Ii') for _ in range(r.count(r.take('H'), 8))]
    return found


def switch(r):
    found = node(r); _, group, default, _ = r.take('BIIB'); found |= {'group': group, 'default': default, 'children': children(r)}
    found['cases'] = {}
    for _ in range(r.take('I')):
        value = r.take('I'); found['cases'][value] = [r.take('I') for _ in range(r.count(r.take('I'), 4))]
    r.skip(r.count(r.take('I'), 14) * 14)
    return found


def bus(r):
    """A channel of the mixer. Only its own fixed level is read; what the game changes while it runs is not in a bank."""
    parent = r.take('I')
    if not parent: r.skip(4)
    ids = r.take(f'{r.take("B")}s'); values = {key: r.take('4s') for key in ids}; r.at = r.end
    return {'parent': parent, 'values': values}


def layers(r):
    found = node(r); found['children'] = children(r); found['fades'] = []
    for _ in range(r.take('I')):
        r.skip(4); curves(r); parameter = r.take('I'); r.skip(1)
        for _ in range(r.take('I')):
            child, size = r.take('II'); found['fades'].append((parameter, child, [r.take('ffI') for _ in range(r.count(size, 12))]))
    r.skip(1)
    return found


READ = {SOUND: sound, ACTION: action, EVENT: lambda r: {'actions': [r.take('I') for _ in range(r.count(r.number(), 4))]},
        RANDOM: container, SWITCH: switch, MIXER: lambda r: {**node(r), 'children': children(r)}, LAYER: layers, BUS: bus, SIDE_BUS: bus}


class Bank:
    """One bank file: `media` is {sound id: (offset, size)} inside `data`, `items` {object id: (type, its values)}."""
    def __init__(self, data):
        self.data = data; self.media, self.items = {}, {}; self.id = None
        at, index, start, objects = 0, None, None, None
        while at + 8 <= len(data):
            name, size = data[at:at + 4], struct.unpack_from('<I', data, at + 4)[0]; at += 8
            if at + size > len(data): raise BankError('The sound bank is cut off.')
            if name == b'BKHD':
                version, self.id = struct.unpack_from('<II', data, at)
                if version != VERSION: raise BankError(f'The sound bank has format {version}; this tool reads format {VERSION}.')
            elif self.id is None: raise BankError('This is not a sound bank.')
            elif name == b'DIDX': index = (at, size)
            elif name == b'DATA': start = (at, size)
            elif name == b'HIRC': objects = (at, size)
            at += size
        if self.id is None: raise BankError('This is not a sound bank.')
        if index and start:
            for row in range(index[0], index[0] + index[1] - 11, 12):
                media, offset, size = struct.unpack_from('<III', data, row)
                if offset + size > start[1]: raise BankError('A sound lies outside its bank.')
                self.media[media] = (start[0] + offset, size)
        if objects:
            r = Reader(data, objects[0], objects[0] + objects[1])
            for _ in range(r.take('I')):
                kind, size = r.take('BI'); end = r.at + r.count(size, 1); key = r.take('I')
                if kind in READ:
                    inner = Reader(data, r.at, end); value = READ[kind](inner)
                    if inner.at != end: raise BankError(f'Object {key} (type {kind}) of the sound bank is laid out in an unknown way.')
                    self.items[key] = (kind, value)
                r.at = end


def level(points, x):
    """The value of a curve at x. Straight lines between its points."""
    if not points: return 0.0
    if x <= points[0][0]: return points[0][1]
    for (a, low, _), (b, high, _) in zip(points, points[1:]):
        if a <= x <= b: return low + (high - low) * (x - a) / (b - a) if b > a else high
    return points[-1][1]


class Event:
    """What one event plays for given switch values and game parameters, over one or more banks."""
    def __init__(self, banks, switches=None, parameters=None):
        self.banks, self.switches, self.parameters = list(banks), switches or {}, parameters or {}

    def find(self, key):
        for bank in self.banks:
            if key in bank.items: return bank.items[key]
        return None, None

    def own(self, item):
        """(gain, cents, seconds) an object adds, with the middle of every random range; gain 0 when a curve mutes it."""
        def value(key):
            low, high = item['ranges'].get(key, (b'\0' * 4,) * 2); set_ = real(item['values'][key]) if key in item['values'] else 0.0
            return set_ + (real(low) + real(high)) / 2
        decibels = value(VOLUME) + value(MAKE_UP) + value(OUTPUT); gain = 1.0
        for parameter, target, scaling, points in item['curves']:
            if target != VOLUME or parameter not in self.parameters: continue
            y = level(points, self.parameters[parameter])
            # Scaling 2 stores a volume as -1 (silent) to 0 (unchanged) to 1.
            if scaling == 2: gain *= max(0.0, 1 + y) if y <= 0 else 1 / max(1e-3, 1 - y)
            else: decibels += y
        return gain * 10 ** (decibels / 20), value(PITCH), value(INITIAL_DELAY)

    def mixer(self, key):
        """The level of a mixer channel together with every channel it runs into; 1 when the bank of the mixer was not read."""
        decibels, seen = 0.0, set()
        while key and key not in seen:
            seen.add(key); kind, item = self.find(key)
            if kind not in (BUS, SIDE_BUS): break
            decibels += sum(real(item['values'][value]) for value in (VOLUME, BUS_VOLUME, MAKE_UP) if value in item['values']); key = item['parent']
        return 10 ** (decibels / 20)

    def tree(self, key, seen=(), out=0):
        """The playing tree below an object: ('sound', media, ...) leaves, ('all', parts) and ('one', parts)."""
        kind, item = self.find(key)
        if kind is None or key in seen or len(seen) > 32: return None
        gain, cents, delay = self.own(item); out = item['bus'] or out
        if gain <= 0: return None
        if kind == SOUND:
            loop = whole(item['values'][LOOP]) if LOOP in item['values'] else 1
            return ('sound', {'media': item['media'], 'plugin': item['plugin'], 'stream': item['stream'], 'loop': loop, 'gain': gain * self.mixer(out), 'cents': cents, 'delay': delay})
        if kind == RANDOM: keys, mode = [key for key, _ in item['playlist']] or item['children'], 'row' if item['sequence'] else 'one'
        elif kind == SWITCH: keys, mode = item['cases'].get(self.switches.get(item['group'], item['default']), []), 'all'
        elif kind == LAYER:
            silent = {child for parameter, child, points in item['fades'] if parameter in self.parameters and level(points, self.parameters[parameter]) <= 0}
            keys, mode = [child for child in item['children'] if child not in silent], 'all'
        else: return None
        parts = [part for part in (self.tree(child, (*seen, key), out) for child in keys) if part]
        return (mode, {'gain': gain, 'cents': cents, 'delay': delay, 'parts': parts}) if parts else None

    def above(self, key):
        """The level and pitch an object takes over from the containers above it, and the mixer channel they play into."""
        gain, cents, out, seen = 1.0, 0.0, 0, set(); _, item = self.find(key)
        while item and item['parent'] and item['parent'] not in seen:
            seen.add(item['parent']); _, item = self.find(item['parent'])
            if item: more, pitch, _ = self.own(item); gain *= more; cents += pitch; out = out or item['bus']
        return gain, cents, out

    def trees(self, event):
        """One tree per play action of the event: [(delay in seconds, inherited gain, inherited cents, tree)]."""
        kind, item = self.find(event); found = []
        if kind != EVENT: return found
        for key in item['actions']:
            kind, step = self.find(key)
            if kind != ACTION or step['kind'] != PLAY: continue
            gain, cents, out = self.above(step['target'])
            if tree := self.tree(step['target'], out=out): found.append((whole(step['values'].get(ACTION_DELAY, b'\0' * 4)) / 1000, gain, cents, tree))
        return found


def variants(tree):
    """The largest number of choices any random group of the tree has."""
    kind, item = tree
    return 1 if kind == 'sound' else max([len(item['parts']) if kind in ('one', 'row') else 1, *map(variants, item['parts'])])


def play(tree, choice, gain=1.0, cents=0.0, delay=0.0):
    """The sounds of one variant, as layers: every random group takes its member number `choice` (counted round)."""
    kind, item = tree; gain *= item['gain']; cents += item['cents']; delay += item['delay']
    if kind == 'sound': return [{**item, 'gain': gain, 'cents': cents, 'delay': delay}]
    parts = item['parts'] if kind == 'all' else [item['parts'][choice % len(item['parts'])]]
    return [layer for part in parts for layer in play(part, choice, gain, cents, delay)]
