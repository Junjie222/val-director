"""mapkit environment: the map's sun, sky light and its cubemap (IBL), height fog, post-process and path-tracer lamps, in the
file formats the Studio already reads for Pearl (stdlib only).

Stages:
    envdump      MapEnv.exe under run-locked.ps1: every environment export (light components, fog, atmosphere, post-process,
                 reflection captures) of every census level as cooked JSON, light world transforms and the raw mips of every
                 SkyLight cubemap -> <out>/envdump/
    environment  selects and writes the map pack's environment layers -> <out>/env/
                     source-lighting/  sun + sky component JSON  (layer "sun" {sun, sky})
                     source-fog/       height fog component JSON (layer "fog") + post-process volume JSON (not a layer yet)
                     source-ibl/       raw PF_FloatRGBA mip 0 of the sky cubemap + its probe JSON (layer "ibl", face)
                     source-lights/    <code>-lights.bin, 28 float32 per lamp (layer "lamps")
                 and env/environment-evidence.json (every candidate, every rule decision, the SH9 of the cubemap)
    env-verify   re-reads the products against the app loaders' rules -> <out>/env/verification.json, env/map-pack-layers.json
    env-compare  validation map only: the same products against the app's existing Pitt files (hash equality where the
                 format allows it) -> <out>/env-compare/env-compare.json
    --tag <name> environment / env-verify / env-compare write <out>/<name>/ (and <name>-compare/) from the same dump instead of
                 env/, so a rerun never replaces published products; mapkit.py same-products compares two such folders

Rules (map-agnostic; every one is recorded in the evidence):
  * Only components of levels the plan includes (persistent, art, lighting) are candidates; levels the plan excludes (live
    updates, modes, design, ...) never contribute. A component whose owner actor is bHidden, or that has bAffectsWorld or
    bVisible false, is refused.
  * Sun: the DirectionalLightComponent of an included level; several -> the highest Intensity (ties refuse).
  * Sky: the SkyLightComponents of included levels. Several (Corrode has two) -> the dominant one, highest Intensity x
    (1 + IndirectLightingIntensity) (ties refuse). The others are listed as bake-only: every Corrode/Pearl sky light is
    Static, so its diffuse and bounce are already in the lightmaps; only the chosen one drives the app's sky tint, sky
    radiance and IBL. Inferred: UE4 renders one SkyLight at run time (the most recently registered), an order not
    recoverable offline.
  * IBL: the chosen sky light's SLS_SpecifiedCubemap TextureCube, raw mip 0 (PF_FloatRGBA, 6 faces, face = SizeX). Its SH9
    irradiance is computed here exactly as SourceIbl.Load does (evidence only; the app recomputes it).
  * Fog: the ExponentialHeightFogComponent of an included level; several -> the highest FogDensity x FogMaxOpacity.
  * Post-process: the unbound PostProcessVolume of an included level with the highest Priority (written for reference; the
    app has no post-process layer and keeps its own exposure).
  * Lamps: every Point/Spot/RectLightComponent of an included level, in census level order then export order, converted with
    pathtrace-pass-20261017/build_lights_data.py's formulas (UE4 ComputeLightBrightness units). Skipped: Intensity <= 0 or no
    transform (as that script), and disabled lights: bAffectsWorld false, bVisible false or a bHidden owner (the game neither
    renders nor bakes them; Pearl has none, so its file is unchanged). Lamps kilometres outside the map are left out when the app's lamp
    box cannot hold them (within_reach), and named.
  * Missing properties: a cooked component omits every property equal to its archetype. When the app reads a property the
    export lacks, the product is the cooked JSON plus that UE4 engine class default, listed under "MvmResolvedDefaults"
    (e.g. Corrode's Sun_0 has no LightColor: ULightComponentBase's FColor::White). Only defaults listed in DEFAULTS are
    filled; any other missing property refuses the layer."""
import hashlib
import json
import math
import os
import struct
import time
from pathlib import Path

from mk_common import HERE, Stopped, is_game_refusal, log, map_identity, non_retryable_refusal, read_json, run_native, sha256, valorant_named_processes, valorant_running, write_json
from mk_lamp_bake import lamp_bake_evidence

MAP_ENV = Path(os.environ.get('MVM_MAP_ENV', str(HERE / 'MapEnv' / 'bin' / 'Release' / 'net10.0' / 'MapEnv.exe')))


def envdump(out, map_path):
    """Dumps every census level's environment exports once; returns the env.json document."""
    out = Path(out)
    target = out / 'envdump'
    if (target / 'env.json').exists():
        doc = read_json(target / 'env.json')
        if doc.get('Map') != map_path:
            raise SystemExit(f'{target} belongs to {doc.get("Map")}, not {map_path}')
        log('envdump exists:', doc['Counts'])
        return doc
    if target.exists():
        n = 1
        while (out / f'envdump.incomplete-{n}').exists():
            n += 1
        target.rename(out / f'envdump.incomplete-{n}')
    if not MAP_ENV.exists():
        raise SystemExit(f'MapEnv.exe missing: build it with {HERE / "MapEnv" / "build.ps1"}')
    census = read_json(out / 'census' / 'census.json')
    if census.get('Map') != map_path:
        raise SystemExit('census belongs to another map')
    levels = [l['Package'] for l in census['Levels'] if not l.get('Error')]
    request = out / 'env-levels.json'
    if request.exists():
        if read_json(request)['levels'] != levels:
            raise SystemExit(f'{request} lists other levels than the census; move it aside')
    else:
        write_json(request, dict(schema='mapkit-env-levels/1', map=map_path, levels=levels))
    lines, code, fatal_refusal = [], None, None
    for attempt in range(4):
        # run_locked queues on the machine-wide mutex the Studio checks also hold; the tool still refuses any *VALORANT*
        # process (an app started outside the mutex): then wait for it and retry, as the builtdata stage does.
        code, lines = run_native(MAP_ENV, [request, target], 30)
        fatal_refusal = non_retryable_refusal(code, lines)
        if fatal_refusal is not None:
            break
        if not is_game_refusal(code, lines) or valorant_running():
            break
        if target.exists() and not (target / 'env.json').exists():
            target.rename(out / f'envdump.refused-{attempt + 1}-{int(time.time())}')
        waited = 0
        while valorant_named_processes() and not valorant_running() and waited < 1800:
            time.sleep(30)
            waited += 30
        log(f'refused by a non-game VALORANT* process; waited {waited} s, retrying')
    n = 1
    while (out / f'envdump-run-{n}.log').exists():
        n += 1
    (out / f'envdump-run-{n}.log').write_text('\n'.join(lines), encoding='utf-8')
    if fatal_refusal is not None:
        raise SystemExit(f'envdump failed (exit {code}): {fatal_refusal}; see {out / f"envdump-run-{n}.log"}')
    if is_game_refusal(code, lines) and valorant_running():
        raise Stopped('VALORANT is running. Close the game first.')
    if not (target / 'env.json').exists():
        raise SystemExit(f'envdump failed (exit {code}); see {out / f"envdump-run-{n}.log"}')
    doc = read_json(target / 'env.json')
    log(f'envdump exit {code}:', doc['Counts'])
    return doc


# ------------------------------------------------------------------------------------------------------------ class defaults
# UE4 engine class defaults (constructor values) used only when a cooked component omits a property the app reads. Each entry
# names its source; nothing else is ever filled in. Hex is CUE4Parse's display form (FLinearColor -> sRGB FColor).
DEFAULTS = {
    'DirectionalLightComponent': {
        'LightColor': ({'B': 255, 'G': 255, 'R': 255, 'A': 255, 'Hex': 'FFFFFF'}, 'ULightComponentBase constructor: LightColor = FColor::White'),
        'IndirectLightingIntensity': (1.0, 'ULightComponentBase constructor: IndirectLightingIntensity = 1.0'),
    },
    'SkyLightComponent': {
        'LightColor': ({'B': 255, 'G': 255, 'R': 255, 'A': 255, 'Hex': 'FFFFFF'}, 'ULightComponentBase constructor: LightColor = FColor::White'),
        'Intensity': (1.0, 'USkyLightComponent constructor: Intensity = 1'),
        'IndirectLightingIntensity': (1.0, 'ULightComponentBase constructor: IndirectLightingIntensity = 1.0'),
    },
    'ExponentialHeightFogComponent': {
        'FogDensity': (0.02, 'UExponentialHeightFogComponent constructor: FogDensity = 0.02'),
        'FogHeightFalloff': (0.2, 'UExponentialHeightFogComponent constructor: FogHeightFalloff = 0.2'),
        'FogMaxOpacity': (1.0, 'UExponentialHeightFogComponent constructor: FogMaxOpacity = 1'),
        'StartDistance': (0.0, 'UExponentialHeightFogComponent constructor: StartDistance = 0'),
        'FogInscatteringLuminance': ({'R': 0.447, 'G': 0.638, 'B': 1.0, 'A': 1.0}, 'UExponentialHeightFogComponent constructor: fog inscattering colour (0.447, 0.638, 1.0)'),
        'DirectionalInscatteringLuminance': ({'R': 0.25, 'G': 0.25, 'B': 0.125, 'A': 1.0}, 'UExponentialHeightFogComponent constructor: directional inscattering colour (0.25, 0.25, 0.125)'),
    },
}
# Properties each app loader reads (SourceLighting, SourceLightmaps.SkyRadiance, GpuPathTracer.LoadTraceSettings, SourceFog).
APP_READS = {
    'DirectionalLightComponent': ('RelativeRotation', 'LightColor', 'Intensity', 'IndirectLightingIntensity'),
    'SkyLightComponent': ('LightColor', 'Intensity', 'IndirectLightingIntensity'),
    'ExponentialHeightFogComponent': ('FogDensity', 'FogHeightFalloff', 'FogMaxOpacity', 'StartDistance', 'RelativeLocation', 'FogInscatteringLuminance', 'DirectionalInscatteringLuminance'),
}


def srgb_hex(r, g, b):
    """FLinearColor -> sRGB FColor hex (UE4 FLinearColor::ToFColor(true))."""
    def ch(c):
        c = max(0.0, min(1.0, c))
        s = c * 12.92 if c <= 0.0031308 else 1.055 * c ** (1 / 2.4) - 0.055
        return int(math.floor(s * 255.999))
    return '%02X%02X%02X' % (ch(r), ch(g), ch(b))


def resolve_component(cooked_path, cls, absolute=None):
    """Returns (bytes, resolved list). The cooked JSON bytes unchanged when every property the app reads is present; otherwise
    the cooked JSON plus the listed UE4 class defaults under Properties, and a top-level MvmResolvedDefaults list. Refuses
    (SystemExit) a missing property without a listed default."""
    raw = Path(cooked_path).read_bytes()
    doc = json.loads(raw.decode('utf-8'))
    props = doc.setdefault('Properties', {})
    resolved = []
    for name in APP_READS.get(cls, ()):
        if name in props:
            continue
        if name == 'RelativeLocation' and absolute and absolute.get('root_component') and absolute.get('TranslationUECm'):
            t = absolute['TranslationUECm']
            props[name] = {'X': t[0], 'Y': t[1], 'Z': t[2]}
            resolved.append(dict(Property=name, Value=props[name], Source='absolute transform of the root scene component (MapEnv GetAbsoluteTransform)'))
            continue
        if name not in DEFAULTS.get(cls, {}):
            raise SystemExit(f'{cls} {cooked_path} lacks {name} and no engine default is listed for it; refusing')
        value, source = DEFAULTS[cls][name]
        value = dict(value) if isinstance(value, dict) else value
        if isinstance(value, dict) and 'Hex' not in value:
            value['Hex'] = srgb_hex(value['R'], value['G'], value['B'])
        props[name] = value
        resolved.append(dict(Property=name, Value=value, Source=source))
    if not resolved:
        return raw, []
    doc['MvmResolvedDefaults'] = resolved
    return (json.dumps(doc, indent=2, ensure_ascii=False) + '\n').encode('utf-8'), resolved


# --------------------------------------------------------------------------------------------------------------- cubemap SH
def cubemap_sh9(raw, face):
    """SourceIbl.Load's SH9 irradiance (UE D3D major-axis face order +X,-X,+Y,-Y,+Z,-Z) and mean irradiance luminance."""
    h = struct.unpack('<%de' % (len(raw) // 2), raw)
    rgb = []
    for i in range(face * face * 6):
        r, g, b = h[i * 4], h[i * 4 + 1], h[i * 4 + 2]
        if not all(math.isfinite(v) and v >= 0 for v in (r, g, b)):
            raise SystemExit('cubemap holds a non-finite or negative texel')
        rgb.append((r, g, b))

    def direction(f, u, v):
        sc, tc = 2 * u - 1, 2 * v - 1
        return [(1, -tc, -sc), (-1, -tc, sc), (sc, 1, tc), (sc, -1, -tc), (sc, -tc, 1), (-sc, -tc, -1)][f]

    def basis(x, y, z):
        return [.282095, .488603 * y, .488603 * z, .488603 * x, 1.092548 * x * y, 1.092548 * y * z, .315392 * (3 * z * z - 1), 1.092548 * x * z, .546274 * (x * x - y * y)]
    sh = [0.0] * 27
    face_mean = [[0.0, 0.0, 0.0] for _ in range(6)]
    for f in range(6):
        for y in range(face):
            for x in range(face):
                u, v = (x + .5) / face, (y + .5) / face
                dx, dy, dz = direction(f, u, v)
                l = math.sqrt(dx * dx + dy * dy + dz * dz)
                a, b = 2 * u - 1, 2 * v - 1
                w = 4 / (1 + a * a + b * b) ** 1.5 / (face * face)
                bs = basis(dx / l, dy / l, dz / l)
                c = rgb[(f * face + y) * face + x]
                for n in range(9):
                    for k in range(3):
                        sh[n * 3 + k] += bs[n] * c[k] * w
                for k in range(3):
                    face_mean[f][k] += c[k] / (face * face)
    band = [math.pi] + [2 * math.pi / 3] * 3 + [math.pi / 4] * 5
    for n in range(9):
        for k in range(3):
            sh[n * 3 + k] *= band[n]
    total, samples = 0.0, 2000
    for i in range(samples):
        z = 1 - 2 * (i + .5) / samples
        r = math.sqrt(1 - z * z)
        ph = i * math.pi * (3 - math.sqrt(5))
        bs = basis(r * math.cos(ph), r * math.sin(ph), z)
        e = [sum(sh[n * 3 + k] * bs[n] for n in range(9)) for k in range(3)]
        total += .2126 * max(0, e[0]) + .7152 * max(0, e[1]) + .0722 * max(0, e[2])
    lum = lambda c: .2126 * c[0] + .7152 * c[1] + .0722 * c[2]
    return dict(sh9=[round(x, 7) for x in sh], mean_irradiance_luminance=round(total / samples, 7),
                face_mean_rgb=[[round(c, 5) for c in m] for m in face_mean], face_mean_luminance=[round(lum(m), 5) for m in face_mean],
                brightest_face=max(range(6), key=lambda f: lum(face_mean[f])), darkest_face=min(range(6), key=lambda f: lum(face_mean[f])))


# ------------------------------------------------------------------------------------------------------------------- lamps
LAMP_TYPES = {'PointLightComponent': 0, 'SpotLightComponent': 1, 'RectLightComponent': 2}


def quat_rotate(q, v):
    x, y, z, w = q
    vx, vy, vz = v
    tx, ty, tz = 2 * (y * vz - z * vy), 2 * (z * vx - x * vz), 2 * (x * vy - y * vx)
    return (vx + w * tx + (y * tz - z * ty), vy + w * ty + (z * tx - x * tz), vz + w * tz + (x * ty - y * tx))


def lamp_row(cls, p, transform):
    """build_lights_data.py's 28-float row (None = skipped: Intensity <= 0 or no transform)."""
    t = LAMP_TYPES[cls]
    i = p.get('Intensity', 5000 if t != 2 else 4)
    if i <= 0 or not transform:
        return None
    lin = lambda v: (v / 255) / 12.92 if v / 255 <= .04045 else ((v / 255 + .055) / 1.055) ** 2.4
    nat = lambda v: (v[0], -v[1], v[2])
    q = transform['RotationUEQuat']
    pos = nat(transform['TranslationUECm'])
    fwd, right, up = (nat(quat_rotate(q, a)) for a in ((1, 0, 0), (0, 1, 0), (0, 0, 1)))
    units = p.get('IntensityUnits')
    inv = p.get('bUseInverseSquaredFalloff', True)
    if not inv:
        b = i
    elif units == 'ELightUnits::Candelas':
        b = i * 1e4
    elif units == 'ELightUnits::Lumens':
        b = i * 1e4 / (4 * math.pi)
    else:
        b = i * 16
    c = p.get('LightColor', {'R': 255, 'G': 255, 'B': 255})
    inner = math.cos(math.radians(p.get('InnerConeAngle', 0)))
    outer = math.cos(math.radians(p.get('OuterConeAngle', 44)))
    return [t, *pos, *fwd, *right, *up, b, lin(c['R']), lin(c['G']), lin(c['B']), p.get('AttenuationRadius', 1000), p.get('SourceRadius', 0),
            p.get('SourceWidth', 64), p.get('SourceHeight', 64), inner, outer, 1 if inv else 0, p.get('LightFalloffExponent', 8),
            p.get('IndirectLightingIntensity', 1), 1 if p.get('CastShadows', True) else 0, 0]


def pack_lamps(rows):
    return b''.join(struct.pack('<28f', *r) for r in rows)


# ------------------------------------------------------------------------------------------------------------- environment
def candidates(out, dump):
    """Every dumped environment export with its level's plan class and its cooked JSON."""
    out = Path(out)
    plan = {r['package']: r for r in read_json(out / 'plan' / 'levels.json')}
    result = []
    for order, lv in enumerate(dump['Levels']):
        level = lv['Level']
        info = plan.get(level, {})
        for c in lv.get('Components') or []:
            path = out / 'envdump' / c['Written']['File']
            result.append(dict(level=level, level_order=order, level_class=info.get('cls'), level_included=bool(info.get('include')), cls=c['Class'],
                               owner=c['Owner'], owner_class=c.get('OwnerClass'), owner_flags=c.get('OwnerFlags') or {}, export=c['Export'],
                               export_index=c['ExportIndex'], transform=c.get('Transform'), transform_error=c.get('TransformError'), file=str(path),
                               sha256=c['Written']['Sha256'], json=read_json(path)))
    return result


def props(r):
    return r['json'].get('Properties') or {}


def eligible(row):
    """(ok, reason): plan-included level, an owner actor that is not hidden and a component that affects the world."""
    if not row['level_included']:
        return False, f'level excluded by the plan ({row["level_class"]})'
    if row['owner_flags'].get('bHidden') is True:
        return False, 'owner actor bHidden'
    if props(row).get('bAffectsWorld') is False:
        return False, 'bAffectsWorld false (the light is disabled in game and not baked)'
    if props(row).get('bVisible') is False:
        return False, 'component bVisible false'
    return True, 'included level'


def pick(rows, score, what):
    """The single highest-scoring row; refuses an exact tie at the top."""
    if not rows:
        return None, f'no {what} in an included level'
    ranked = sorted(rows, key=lambda r: -score(r))
    if len(ranked) > 1 and score(ranked[0]) == score(ranked[1]):
        raise SystemExit(f'{what}: tie between {ranked[0]["owner"]} and {ranked[1]["owner"]}; add a rule')
    return ranked[0], ('only candidate' if len(ranked) == 1 else f'highest of {len(ranked)}')


def copy_new(src, dst):
    dst.parent.mkdir(parents=True, exist_ok=True)
    with open(dst, 'xb') as f:
        f.write(Path(src).read_bytes())


def environment(out, map_path, tag='env'):
    """Selects sun, sky, cubemap, fog, post-process and lamps from the env dump and writes them in the app's formats into
    <out>/<tag> (default env; a new tag reruns the stage from the same dump, e.g. to show the products are reproducible)."""
    out = Path(out)
    code, _ = map_identity(map_path)
    dump = read_json(out / 'envdump' / 'env.json')
    if dump.get('Map') != map_path:
        raise SystemExit('envdump belongs to another map')
    target = out / tag
    if (target / 'environment-evidence.json').exists():
        log('environment exists:', target)
        return read_json(target / 'environment-evidence.json')
    if target.exists():
        n = 1
        while (out / f'{tag}.incomplete-{n}').exists():
            n += 1
        target.rename(out / f'{tag}.incomplete-{n}')
    rows = candidates(out, dump)
    for r in rows:
        r['eligible'], r['why'] = eligible(r)
    ev = dict(schema='mapkit-environment/1', map=map_path, code=code,
              envdump=dict(file=str(out / 'envdump' / 'env.json'), sha256=sha256(out / 'envdump' / 'env.json'),
                           archives=[dict(name=c['Name'], toc_sha256=c['TocSha256'], unchanged=c.get('UnchangedAfterRun')) for c in dump['Archives']['Containers']]),
              rules=__doc__[__doc__.index('Rules'):].strip(), candidates={}, products={}, refused=[])
    classes = sorted({r['cls'] for r in rows if r['cls'] not in LAMP_TYPES})
    for cls in classes:
        ev['candidates'][cls] = [dict(level=r['level'], owner=r['owner'], export=r['export'], eligible=r['eligible'], why=r['why'], sha256=r['sha256'],
                                      **{k: v for k, v in dict(mobility=props(r).get('Mobility'), intensity=props(r).get('Intensity'),
                                                               indirect=props(r).get('IndirectLightingIntensity'), cubemap=(props(r).get('Cubemap') or {}).get('ObjectPath'),
                                                               priority=props(r).get('Priority'), unbound=props(r).get('bUnbound'), fog_density=props(r).get('FogDensity')).items() if v is not None})
                                 for r in rows if r['cls'] == cls]
    ev['candidates']['local_lights'] = {lv: sum(1 for r in rows if r['cls'] in LAMP_TYPES and r['level'] == lv) for lv in dict.fromkeys(r['level'] for r in rows if r['cls'] in LAMP_TYPES)}

    def write_component(r, folder, cls):
        absolute = dict(r['transform'] or {}, root_component=not props(r).get('AttachParent'))
        data, resolved = resolve_component(r['file'], cls, absolute)
        name = Path(r['file']).name if not resolved else Path(r['file']).stem + '.resolved.json'
        dst = target / folder / name
        dst.parent.mkdir(parents=True, exist_ok=True)
        with open(dst, 'xb') as f:
            f.write(data)
        return dict(file=f'{folder}/{name}', sha256=sha256(dst), bytes=len(data), cooked_file=r['file'], cooked_sha256=r['sha256'], resolved_defaults=resolved,
                    outer=(r['json'].get('Outer') or {}).get('ObjectName'), level=r['level'], owner=r['owner'], export=r['export'])
    # ---- sun
    suns = [r for r in rows if r['cls'] == 'DirectionalLightComponent' and r['eligible']]
    sun, why = pick(suns, lambda r: props(r).get('Intensity', 10.0), 'directional light')
    if sun:
        if not props(sun).get('RelativeRotation'):
            raise SystemExit('the sun has no RelativeRotation (its archetype default is not reproduced); refusing')
        ev['products']['sun'] = dict(write_component(sun, 'source-lighting', 'DirectionalLightComponent'), rule=why, intensity=props(sun).get('Intensity'),
                                     indirect=props(sun).get('IndirectLightingIntensity'), mobility=props(sun).get('Mobility'), rotation=props(sun).get('RelativeRotation'))
    else:
        ev['refused'].append(dict(layer='sun', reason=why))
    # ---- sky (dominant)
    skies = [r for r in rows if r['cls'] == 'SkyLightComponent' and r['eligible']]
    sky_score = lambda r: props(r).get('Intensity', 1.0) * (1 + props(r).get('IndirectLightingIntensity', 1.0))
    sky, why = pick(skies, sky_score, 'sky light')
    if sky:
        others = [dict(owner=r['owner'], intensity=props(r).get('Intensity', 1.0), indirect=props(r).get('IndirectLightingIntensity', 1.0),
                       cubemap=(props(r).get('Cubemap') or {}).get('ObjectPath'), light_color=props(r).get('LightColor'), mobility=props(r).get('Mobility'),
                       cast_shadows=props(r).get('CastShadows', True), score=sky_score(r),
                       role='bake-only: Static, so its diffuse and bounce are in the lightmaps; the app does not use it at run time')
                  for r in skies if r is not sky]
        total = sum(props(r).get('Intensity', 1.0) for r in skies)
        ev['products']['sky'] = dict(write_component(sky, 'source-lighting', 'SkyLightComponent'), rule=why + ' by Intensity x (1 + IndirectLightingIntensity)',
                                     score=sky_score(sky), intensity=props(sky).get('Intensity'), indirect=props(sky).get('IndirectLightingIntensity'),
                                     light_color=props(sky).get('LightColor'), mobility=props(sky).get('Mobility'), others=others,
                                     share_of_summed_sky_intensity=round(props(sky).get('Intensity', 1.0) / total, 5),
                                     same_cubemap_and_colour_as_others=all((o['cubemap'], json.dumps(o['light_color'], sort_keys=True)) ==
                                                                           ((props(sky).get('Cubemap') or {}).get('ObjectPath'), json.dumps(props(sky).get('LightColor'), sort_keys=True)) for o in others))
        # ---- IBL: the chosen sky light's cubemap
        cube_ref = (props(sky).get('Cubemap') or {}).get('ObjectPath')
        if props(sky).get('SourceType') != 'ESkyLightSourceType::SLS_SpecifiedCubemap' or not cube_ref:
            ev['refused'].append(dict(layer='ibl', reason='the chosen sky light does not specify a cubemap (a captured-scene sky is not recoverable offline)'))
        else:
            package = 'ShooterGame/Content/' + cube_ref.split('.')[0][len('/Game/'):] + '.uasset'
            dumped = [c for c in dump.get('Cubemaps') or [] if c['Dump']['Package'] == package]
            if len(dumped) != 1:
                ev['refused'].append(dict(layer='ibl', reason=f'cubemap {package} dumped {len(dumped)} times'))
            else:
                d = dumped[0]['Dump']
                mip0 = out / 'envdump' / d['Mips'][0]['Written']['File']
                probe = out / 'envdump' / d['Mip0Json']['File']
                face = d['Mips'][0]['SizeX']
                raw = mip0.read_bytes()
                if not (d['PixelFormat'] == 'PF_FloatRGBA' and d['Mips'][0]['SizeY'] == face * 6 and len(raw) == face * face * 6 * 8 and 4 <= face <= 512):
                    ev['refused'].append(dict(layer='ibl', reason=f'cubemap is not PF_FloatRGBA 6 x {face}^2 (format {d["PixelFormat"]}, {len(raw)} bytes)'))
                else:
                    copy_new(mip0, target / 'source-ibl' / mip0.name)
                    copy_new(probe, target / 'source-ibl' / probe.name)
                    ev['products']['ibl'] = dict(file=f'source-ibl/{mip0.name}', sha256=sha256(mip0), bytes=len(raw), face=face, pixel_format=d['PixelFormat'],
                                                 probe_json=f'source-ibl/{probe.name}', probe_json_sha256=sha256(probe), package=package, export=d['Export'],
                                                 mips=d['MipCount'], used_by=dumped[0]['UsedBy'], **cubemap_sh9(raw, face))
    else:
        ev['refused'].append(dict(layer='sky', reason=why))
    # ---- fog
    fogs = [r for r in rows if r['cls'] == 'ExponentialHeightFogComponent' and r['eligible']]
    fog, why = pick(fogs, lambda r: props(r).get('FogDensity', 0.02) * props(r).get('FogMaxOpacity', 1.0), 'height fog')
    if fog:
        ev['products']['fog'] = dict(write_component(fog, 'source-fog', 'ExponentialHeightFogComponent'), rule=why,
                                     **{k: props(fog).get(k) for k in ('FogDensity', 'FogHeightFalloff', 'FogMaxOpacity', 'StartDistance')})
    else:
        ev['refused'].append(dict(layer='fog', reason=why))
    # ---- post-process (reference only)
    ppvs = [r for r in rows if r['cls'] == 'PostProcessVolume' and r['eligible'] and props(r).get('bUnbound') and props(r).get('bEnabled', True)]
    ppv, why = pick(ppvs, lambda r: props(r).get('Priority', 0.0), 'unbound post-process volume')
    if ppv:
        copy_new(ppv['file'], target / 'source-fog' / Path(ppv['file']).name)
        settings = props(ppv).get('Settings') or {}
        ev['products']['post_process'] = dict(file=f'source-fog/{Path(ppv["file"]).name}', sha256=ppv['sha256'], level=ppv['level'], owner=ppv['owner'], export=ppv['export'],
                                              rule=why, priority=props(ppv).get('Priority'),
                                              overrides=sorted(k[len('bOverride_'):] for k, v in settings.items() if k.startswith('bOverride_') and v),
                                              settings={k: v for k, v in settings.items() if not k.startswith('bOverride_')},
                                              note='reference only: the app has no post-process layer')
    # ---- lamps
    lamps, skipped, disabled = [], [], []
    for r in rows:
        if r['cls'] not in LAMP_TYPES or not r['level_included']:
            continue
        if not r['eligible']:
            disabled.append(dict(level=r['level'], owner=r['owner'], export=r['export'], cls=r['cls'], why=r['why'], intensity=props(r).get('Intensity')))
            continue
        row = lamp_row(r['cls'], props(r), r['transform'])
        if row is None:
            skipped.append(dict(level=r['level'], owner=r['owner'], export=r['export'], intensity=props(r).get('Intensity'), transform_error=r['transform_error']))
            continue
        lamps.append(dict(row=row, level=r['level'], owner=r['owner'], export=r['export'], cls=r['cls'],
                          cooked_file=r['file'], cooked_sha256=r['sha256'],
                          mobility=props(r).get('Mobility') or 'absent (unknown)',
                          bake_evidence=lamp_bake_evidence(out, map_path, r['level'], r['file'], r['sha256'])))
    near = within_reach([l['row'] for l in lamps])
    distant = [dict(level=l['level'], owner=l['owner'], export=l['export'], place_ue_cm=[round(v) for v in l['row'][1:4]]) for l, keep in zip(lamps, near) if not keep]
    lamps = [l for l, keep in zip(lamps, near) if keep]
    if distant:
        log(f'environment: {len(distant)} lamps far outside the map are left out')
    if lamps:
        data = pack_lamps([l['row'] for l in lamps])
        name = f'{code.lower()}-lights'
        (target / 'source-lights').mkdir(parents=True, exist_ok=True)
        with open(target / 'source-lights' / f'{name}.bin', 'xb') as f:
            f.write(data)
        manifest = dict(Lights=len(lamps), Skipped=len(skipped) + len(disabled) + len(distant), FloatsPerLight=28, Sha256=hashlib.sha256(data).hexdigest(),
                        Counts={k: sum(1 for l in lamps if l['row'][0] == v) for k, v in (('point', 0), ('spot', 1), ('rect', 2))})
        with open(target / 'source-lights' / f'{name}.json', 'x') as f:
            f.write(json.dumps(manifest, indent=1))
        mobility = {}
        for l in lamps:
            mobility[l['mobility']] = mobility.get(l['mobility'], 0) + 1
        ev['products']['lamps'] = dict(file=f'source-lights/{name}.bin', sha256=manifest['Sha256'], bytes=len(data), lights=len(lamps), counts=manifest['Counts'],
                                       skipped=skipped, disabled=disabled, distant=distant, components=len(lamps) + len(skipped) + len(disabled) + len(distant), mobility=mobility,
                                       per_level={lv: sum(1 for l in lamps if l['level'] == lv) for lv in dict.fromkeys(l['level'] for l in lamps)},
                                       order='census level order, then export order', manifest=f'source-lights/{name}.json',
                                       lamps=[{k: l[k] for k in ('level', 'owner', 'export', 'cls', 'mobility', 'cooked_file', 'cooked_sha256', 'bake_evidence')} for l in lamps])
    write_json(target / 'environment-evidence.json', ev)
    log('environment:', {k: (v.get('file'), v.get('sha256', '')[:12]) for k, v in ev['products'].items()}, 'refused:', ev['refused'])
    return ev


# ------------------------------------------------------------------------------------------------------------------ verify
LAMP_CELL_CM = 400  # GpuPathTracer.LampCellCm
LAMP_CELLS = 8_000_000
NIGHT_REACH_CM = 3000  # GpuAtmosphereTrace.EnsureNightLampCells


def lamp_cells(rows, reach):
    low, high = ([edge(r[1 + k] + side * reach(r) for r in rows) for k in range(3)] for edge, side in ((min, -1), (max, 1)))
    return math.prod(math.ceil((b - a) / LAMP_CELL_CM) for a, b in zip(low, high))


def within_reach(rows):
    """Which lamps the app can take. It keeps them in one box of 4 m cells with a limit; a few lamps that light distant scenery, kilometres from
    all others, make that box too large. Those farthest from the middle lamp go first, until the box fits (their light on that scenery is baked)."""
    if not rows:
        return []
    fits = lambda some: all(lamp_cells(some, reach) <= LAMP_CELLS for reach in (lambda r: r[18], lambda r: min(r[17], NIGHT_REACH_CM)))
    if fits(rows):
        return [True] * len(rows)
    middle = [sorted(r[1 + k] for r in rows)[len(rows) // 2] for k in range(3)]
    order = sorted(range(len(rows)), key=lambda i: max(abs(rows[i][1 + k] - middle[k]) for k in range(3)))
    low, high = 1, len(rows)  # the box only grows with every farther lamp
    while high - low > 1:
        half = (low + high) // 2
        low, high = (half, high) if fits([rows[i] for i in order[:half]]) else (low, half)
    kept = set(order[:low])
    return [i in kept for i in range(len(rows))]


def lamp_grid(data):
    """GpuPathTracer.BuildLampGrid's grid dimensions for a lamp file (it refuses more than 8,000,000 cells)."""
    n = len(data) // 112
    f = struct.unpack('<%df' % (n * 28), data)
    x0 = y0 = z0 = float('inf')
    x1 = y1 = z1 = float('-inf')
    for i in range(n):
        b = i * 28
        r = f[b + 18]
        x0, y0, z0 = min(x0, f[b + 1] - r), min(y0, f[b + 2] - r), min(z0, f[b + 3] - r)
        x1, y1, z1 = max(x1, f[b + 1] + r), max(y1, f[b + 2] + r), max(z1, f[b + 3] + r)
    dims = (math.ceil((x1 - x0) / LAMP_CELL_CM), math.ceil((y1 - y0) / LAMP_CELL_CM), math.ceil((z1 - z0) / LAMP_CELL_CM))
    return f, dims


def env_verify(out, map_path, tag='env'):
    """Re-reads the environment products with the app loaders' rules; writes <tag>/verification.json and, when every check
    passes, <tag>/map-pack-layers.json."""
    out = Path(out)
    target = out / tag
    ev = read_json(target / 'environment-evidence.json')
    checks = []
    warnings = []

    def check(name, ok, detail=None):
        checks.append(dict(check=name, passed=bool(ok), detail=detail))
        return ok
    pr = ev['products']
    for key in ('sun', 'sky', 'ibl', 'fog', 'lamps'):
        p = pr.get(key)
        if p:
            check(f'{key}: file hash equals the evidence', sha256(target / p['file']) == p['sha256'], p['file'])
    if 'sun' in pr:
        s = read_json(target / pr['sun']['file'])
        p = s['Properties']
        check('sun: DirectionalLightComponent of the named actor', s['Type'] == 'DirectionalLightComponent' and s['Outer']['ObjectName'] == pr['sun']['outer'], pr['sun']['outer'])
        rot = p['RelativeRotation']
        pitch, yaw = math.radians(rot['Pitch']), math.radians(rot['Yaw'])
        fwd = (math.cos(pitch) * math.cos(yaw), -(math.cos(pitch) * math.sin(yaw)), math.sin(pitch))
        check('sun: points downward (SourceLighting refuses otherwise)', fwd[2] < 0, dict(forward_native=[round(x, 5) for x in fwd], rotation=rot))
        c = p['LightColor']
        check('sun: LightColor R,G,B bytes with non-zero luminance', all(isinstance(c[k], int) for k in 'RGB') and .2126 * c['R'] + .7152 * c['G'] + .0722 * c['B'] > 0, c)
        check('sun: Intensity and IndirectLightingIntensity are numbers (path tracer)', all(isinstance(p.get(k), (int, float)) for k in ('Intensity', 'IndirectLightingIntensity')),
              dict(intensity=p.get('Intensity'), indirect=p.get('IndirectLightingIntensity')))
        check('sun: Static (direct sun, shadows and bounce are in the bake)', p.get('Mobility') == 'EComponentMobility::Static', p.get('Mobility'))
    if 'sky' in pr:
        s = read_json(target / pr['sky']['file'])
        p = s['Properties']
        check('sky: SkyLightComponent', s['Type'] == 'SkyLightComponent')
        check('sky: Intensity in (0, 100) (SourceLightmaps.SkyRadiance)', 0 < p['Intensity'] < 100, p['Intensity'])
        c = p['LightColor']
        check('sky: LightColor non-black', .2126 * c['R'] + .7152 * c['G'] + .0722 * c['B'] > 0, c)
        check('sky: IndirectLightingIntensity is a number (path tracer)', isinstance(p.get('IndirectLightingIntensity'), (int, float)), p.get('IndirectLightingIntensity'))
        check('sky: Static', p.get('Mobility') == 'EComponentMobility::Static', p.get('Mobility'))
        for o in pr['sky']['others']:
            check(f'sky: other sky light {o["owner"]} is Static (bake-only)', o['mobility'] == 'EComponentMobility::Static', o)
    if 'ibl' in pr:
        i = pr['ibl']
        raw = (target / i['file']).read_bytes()
        check('ibl: face in 4..512 and 6 x face^2 x 8 bytes (SourceIbl.Load)', 4 <= i['face'] <= 512 and len(raw) == i['face'] ** 2 * 48, dict(face=i['face'], bytes=len(raw)))
        sh = cubemap_sh9(raw, i['face'])
        check('ibl: every texel finite and non-negative; mean irradiance > 0', sh['mean_irradiance_luminance'] > 0, sh['mean_irradiance_luminance'])
        lum = sh['face_mean_luminance']
        uniform = max(lum) / min(lum) - 1 < 0.01
        # Brightness was a useful orientation clue for Pearl, not an invariant of authored cubemaps.
        # Preserve the serialized faces exactly; a differing gradient cannot justify rotating source data.
        if not ((sh['brightest_face'] == 4 and sh['darkest_face'] == 5) or uniform):
            warnings.append(dict(check='ibl: native cubemap orientation is unverified by the brightness heuristic',
                                 unverified=True, action='raw serialized face order preserved without rotation',
                                 detail=dict(face_mean_luminance=lum, spread=round(max(lum) / min(lum) - 1, 6), near_uniform=uniform)))
        probe = json.loads((target / i['probe_json']).read_text(encoding='utf-8'))
        check('ibl: probe JSON names this file (size, hash, PF_FloatRGBA)', probe['Sha256'] == i['sha256'] and probe['Bytes'] == len(raw) and probe['PixelFormat'] == 'PF_FloatRGBA', probe)
    if 'fog' in pr:
        s = read_json(target / pr['fog']['file'])
        p = s['Properties']
        check('fog: ExponentialHeightFogComponent of the named actor', s['Type'] == 'ExponentialHeightFogComponent' and s['Outer']['ObjectName'] == pr['fog']['outer'], pr['fog']['outer'])
        check('fog: every property SourceFog reads is present', all(k in p for k in APP_READS['ExponentialHeightFogComponent']) and 'Z' in p['RelativeLocation'] and
              all('Hex' in p[k] and all(c in p[k] for c in 'RGB') for k in ('FogInscatteringLuminance', 'DirectionalInscatteringLuminance')))
        check('fog: density, falloff, opacity in range', 0 < p['FogDensity'] < 1 and p['FogHeightFalloff'] > 0 and 0 < p['FogMaxOpacity'] <= 1 and p['StartDistance'] >= 0,
              {k: p[k] for k in ('FogDensity', 'FogHeightFalloff', 'FogMaxOpacity', 'StartDistance')})
    if 'lamps' in pr:
        data = (target / pr['lamps']['file']).read_bytes()
        check('lamps: 28 float32 per lamp', len(data) % 112 == 0 and len(data) // 112 == pr['lamps']['lights'], len(data) // 112)
        f, dims = lamp_grid(data)
        check('lamps: every value finite', all(math.isfinite(x) for x in f))
        check('lamps: 400 cm lamp grid within the tracer limit (8,000,000 cells)', dims[0] * dims[1] * dims[2] <= 8_000_000, dict(dims=dims, cells=dims[0] * dims[1] * dims[2]))
        check('lamps: types 0..2, unit forward vectors, non-negative brightness and colour', all(f[i * 28] in (0, 1, 2) and abs(math.sqrt(sum(f[i * 28 + 4 + k] ** 2 for k in range(3))) - 1) < 1e-4
                                                                                                and f[i * 28 + 13] >= 0 and min(f[i * 28 + 14:i * 28 + 17]) >= 0 for i in range(len(data) // 112)))
        # A missing cooked Mobility is not a Static default. Some maps have lamps with
        # exact baked shadow data despite that absent property. Re-read those native
        # sources and pins; keep their mobility unknown rather than inventing a state.
        proofs = [lamp_bake_evidence(out, map_path, l['level'], l['cooked_file'], l['cooked_sha256'])
                  for l in pr['lamps']['lamps']]
        check('lamps: explicit Static or exact own-level native baked shadow coverage',
              len(proofs) == pr['lamps']['lights'] and all(p['verified'] and p == l['bake_evidence']
                  for p, l in zip(proofs, pr['lamps']['lamps'])),
              dict(mobility=pr['lamps']['mobility'], native_baked_shadow=sum(p['status'] == 'native_baked_shadow' for p in proofs)))
        for p in proofs:
            if p['verified'] and p['mobility'] is None:
                warnings.append(dict(check='lamp Mobility absent in native cooked properties', unverified=True,
                    action='Mobility remains unknown; exact native registry shadow coverage verified separately',
                    detail=p))
    passed = all(c['passed'] for c in checks)
    doc = dict(schema='mapkit-env-verification/1', map=map_path, passed=sum(c['passed'] for c in checks), total=len(checks), checks=checks, warnings=warnings)
    write_json(target / 'verification.json', doc, overwrite=True)
    log(f'env-verify: {doc["passed"]}/{doc["total"]}')
    for c in checks:
        if not c['passed']:
            log('  FAILED', c['check'], c['detail'])
    if passed:
        layers, copy, files = {}, {}, {}
        if 'sun' in pr and 'sky' in pr:
            layers['sun'] = dict(sun=dict(file=pr['sun']['file'], sha256=pr['sun']['sha256'], outer=pr['sun']['outer']), sky=dict(file=pr['sky']['file'], sha256=pr['sky']['sha256']))
        if 'fog' in pr:
            layers['fog'] = dict(file=pr['fog']['file'], sha256=pr['fog']['sha256'], outer=pr['fog']['outer'])
        if 'ibl' in pr:
            # `face` is the documented key (DataPacks: "ibl (face)"); SourceIbl.Load reads the face size through LayerFile.Count, i.e. the
            # `count` key with fallback 64, so `count` carries the same value or a 32-px cubemap would be refused as "size changed".
            layers['ibl'] = dict(file=pr['ibl']['file'], sha256=pr['ibl']['sha256'], face=pr['ibl']['face'], count=pr['ibl']['face'])
        if 'lamps' in pr:
            layers['lamps'] = dict(file=pr['lamps']['file'], sha256=pr['lamps']['sha256'])
        for folder in sorted({p['file'].split('/')[0] for p in pr.values() if p.get('file')}):
            copy[folder + '/'] = str(target / folder)
            for f in sorted((target / folder).iterdir()):
                files[f'{folder}/{f.name}'] = dict(bytes=f.stat().st_size, sha256=sha256(f))
        write_json(target / 'map-pack-layers.json', dict(schema='mapkit-env-layers/1', map=map_path, copy_into_pack=copy, layers=layers, files=files,
                   note='Hard-link (or copy) each folder into the map pack under the same name and merge `layers` into the pack manifest (tools/replaykit README, '
                        'mvm-map-pack-1). The sun layer also enables the lightmaps upload (lighting/map-pack-layers.json). post_process is reference only.'), overwrite=True)
        log('env layers ->', target / 'map-pack-layers.json')
    return doc


# ----------------------------------------------------------------------------------------------------------------- compare
def json_diff(a, b, path=''):
    """Paths where two JSON values differ."""
    if isinstance(a, dict) and isinstance(b, dict):
        out = []
        for k in list(a) + [k for k in b if k not in a]:
            if k not in a or k not in b:
                out.append(f'{path}/{k}: only in {"new" if k in b else "reference"}')
            else:
                out += json_diff(a[k], b[k], f'{path}/{k}')
        return out
    if isinstance(a, list) and isinstance(b, list) and len(a) == len(b):
        return [d for i, (x, y) in enumerate(zip(a, b)) for d in json_diff(x, y, f'{path}[{i}]')]
    return [] if a == b else [f'{path}: reference {json.dumps(a)[:120]} new {json.dumps(b)[:120]}']


def env_compare(out, map_path, ref_lighting, ref_fog, ref_ibl, ref_lights, ref_lamp_order=None, tag='env'):
    """Validation map: compares the environment products with the app's existing files (folders of the built-in layers).
    Writes <out>/env-compare/ for the default tag, <out>/<tag>-compare/ otherwise."""
    out = Path(out)
    env = out / tag
    ev = read_json(env / 'environment-evidence.json')
    pr = ev['products']
    rows = []

    def same_file(what, new, ref):
        a, b = sha256(new), sha256(ref)
        rows.append(dict(item=what, new=str(new), reference=str(ref), new_sha256=a, reference_sha256=b, byte_identical=a == b))
    pick = lambda folder, pattern: sorted(Path(folder).glob(pattern))
    same_file('sun', env / pr['sun']['file'], pick(ref_lighting, '*Sun*')[0])
    same_file('sky', env / pr['sky']['file'], pick(ref_lighting, '*Sky*')[0])
    same_file('fog', env / pr['fog']['file'], pick(ref_fog, '*HeightFog*')[0])
    same_file('ibl mip 0', env / pr['ibl']['file'], pick(ref_ibl, '*-mip0.bin')[0])
    same_file('ibl probe json', env / pr['ibl']['probe_json'], pick(ref_ibl, '*-mip0.json')[0])
    if 'post_process' in pr:
        ref = pick(ref_fog, '*PostProcess*')[0]
        same_file('post-process volume', env / pr['post_process']['file'], ref)
        rows[-1]['json_differences'] = json_diff(read_json(ref), read_json(env / pr['post_process']['file']))
    ref_bin = pick(ref_lights, '*-lights.bin')[0]
    new_bin = env / pr['lamps']['file']
    a, b = new_bin.read_bytes(), ref_bin.read_bytes()
    A, B = [a[i:i + 112] for i in range(0, len(a), 112)], [b[i:i + 112] for i in range(0, len(b), 112)]
    lamp = dict(item='lamps', new=str(new_bin), reference=str(ref_bin), new_lights=len(A), reference_lights=len(B), byte_identical=a == b, same_multiset=sorted(A) == sorted(B))
    if ref_lamp_order:
        order = read_json(ref_lamp_order)
        lamps = pr['lamps']['lamps']
        idx = sorted(range(len(lamps)), key=lambda i: (order.index(lamps[i]['level']) if lamps[i]['level'] in order else len(order), i))
        lamp['reference_level_order'] = str(ref_lamp_order)
        lamp['byte_identical_in_reference_level_order'] = b''.join(A[i] for i in idx) == b
    rows.append(lamp)
    doc = dict(schema='mapkit-env-compare/1', map=map_path, rows=rows,
               summary={r['item']: ('byte-identical' if r.get('byte_identical') else 'byte-identical in reference level order' if r.get('byte_identical_in_reference_level_order')
                                    else 'same lamps, other order' if r.get('same_multiset') else f'differs: {r.get("json_differences")}') for r in rows})
    write_json(out / ('env-compare' if tag == 'env' else f'{tag}-compare') / 'env-compare.json', doc, overwrite=True)
    log('env-compare:', json.dumps(doc['summary'], indent=1))
    return doc
