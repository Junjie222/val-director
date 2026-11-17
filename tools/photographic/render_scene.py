"""Render an MVM frame with authored photographic materials in Blender/Cycles.

This is an alternate art treatment, not a translation of the native Ares skin shader.
Run with Blender --background --factory-startup --disable-autoexec --python this.py
-- <export-directory> <new.png> [--samples N] [--materials <material-pack-directory>].
"""
import argparse
from array import array
import hashlib
import json
import math
from pathlib import Path
import re
import struct
import sys
import time
import warnings


def local_file(root, relative):
    """Resolve a pinned local asset without allowing an absolute or escaping path."""
    root = Path(root).resolve()
    if not isinstance(relative, str) or not relative or Path(relative).is_absolute():
        raise ValueError('Asset paths must be relative to their export directory')
    path = (root / relative).resolve()
    if not path.is_relative_to(root):
        raise ValueError('Asset path leaves its export directory')
    return path


def _finite_vector(value, name):
    if (not isinstance(value, list) or len(value) != 3 or
            any(isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v) for v in value)):
        raise ValueError(name + ' must contain three finite numbers')
    return value


def validate_scene(data):
    if data.get('schema') != 'mvm-photographic-scene-1':
        raise ValueError('Unsupported photographic scene schema')
    camera = data['camera']
    _finite_vector(camera['position'], 'Camera position')
    forward = _finite_vector(camera['forward'], 'Camera forward')
    up = _finite_vector(camera['up'], 'Camera up')
    fn = sum(v * v for v in forward)
    un = sum(v * v for v in up)
    if fn < 1e-10 or un < 1e-10 or abs(sum(a * b for a, b in zip(forward, up))) / math.sqrt(fn * un) > .999:
        raise ValueError('Camera forward and up must define a frame')
    if not 1 < camera['horizontalFovDegrees'] < 179:
        raise ValueError('Horizontal camera FOV is outside its valid range')
    for field, low, high in [('width', 16, 8192), ('height', 16, 8192), ('samples', 1, 65536)]:
        value = data['render'][field]
        if isinstance(value, bool) or not isinstance(value, int) or not low <= value <= high:
            raise ValueError('Render ' + field + ' is outside its valid range')
    if 'nativeFinish' in data['render'] and not isinstance(data['render']['nativeFinish'], bool):
        raise ValueError('Render nativeFinish must be a boolean')
    lighting = data.get('lighting', {})
    if not isinstance(lighting, dict):
        raise ValueError('Lighting must be an object')
    for field in ('sunStrength', 'skyStrength', 'cameraFillPower'):
        if field not in lighting:
            continue
        value = lighting[field]
        if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value) or value < 0:
            raise ValueError('Lighting ' + field + ' must be a finite nonnegative number')
    if 'sunRgb' in lighting:
        rgb = _finite_vector(lighting['sunRgb'], 'Lighting sunRgb')
        if any(channel < 0 for channel in rgb):
            raise ValueError('Lighting sunRgb must be nonnegative')


def sun_rgb(lighting):
    """Prefer the exported native effective tint; retain legacy metadata behavior."""
    if 'sunRgb' in lighting:
        return tuple(lighting['sunRgb'])
    warmth = max(0, min(float(lighting.get('sunWarmth', .35)), 1))
    return (1, 1 - .14 * warmth, 1 - .28 * warmth)


def write_scene_linear_plate(path, width, height, pixels_bottom_up):
    """Write Blender's raw linear RGBA pixels as the native finish interchange."""
    if any(isinstance(v, bool) or not isinstance(v, int) or v <= 0 for v in (width, height)):
        raise ValueError('Linear plate dimensions must be positive integers')
    pixels = pixels_bottom_up if isinstance(pixels_bottom_up, array) and pixels_bottom_up.typecode == 'f' else array('f', pixels_bottom_up)
    if pixels.itemsize != 4 or len(pixels) != width * height * 4 or any(not math.isfinite(v) for v in pixels):
        raise ValueError('Linear plate needs one complete finite float32 RGBA frame')
    # A native float array needs a byte swap only on a big-endian host.
    if sys.byteorder != 'little':
        pixels = array('f', pixels)
        pixels.byteswap()
    header = struct.pack('<8sII', b'MVMPHOTO', width, height)
    digest = hashlib.sha256()
    path = Path(path)
    with path.open('xb') as stream:
        stream.write(header)
        digest.update(header)
        row_bytes = width * 4 * 4
        raw = memoryview(pixels).cast('B')
        for y in range(height - 1, -1, -1):
            row = raw[y * row_bytes:(y + 1) * row_bytes]
            stream.write(row)
            digest.update(row)
    return {'path': str(path), 'sha256': digest.hexdigest(), 'width': width, 'height': height,
            'header': {'magic': 'MVMPHOTO', 'bytes': 16, 'dimensions': 'uint32 little-endian width,height'},
            'encoding': 'float32 little-endian RGBA interleaved', 'colorSpace': 'scene-linear Rec.709',
            'orientation': 'top-down', 'alpha': 'straight', 'graded': False}


def save_scene_linear_plate(scene, scene_root, output):
    """Reload a float EXR, since Render Result.pixels is not reliable in background renders.

    OpenEXR stores scene-linear radiance, independently of the PNG's AgX view,
    look, exposure and gamma. Keep the intermediate inside the exported scene.
    """
    import bpy
    scratch = Path(scene_root) / (Path(output).name + '.scene-linear.exr')
    if scratch.exists():
        raise FileExistsError('Photographic linear intermediate must be new: ' + str(scratch))
    settings = scene.render.image_settings
    original = (settings.file_format, settings.color_mode, settings.color_depth)
    try:
        settings.file_format = 'OPEN_EXR'
        settings.color_mode = 'RGBA'
        settings.color_depth = '32'
        settings.exr_codec = 'ZIP'
        bpy.data.images['Render Result'].save_render(str(scratch), scene=scene)
    finally:
        settings.file_format, settings.color_mode, settings.color_depth = original
    linear = bpy.data.images.load(str(scratch), check_existing=False)
    try:
        if linear.colorspace_settings.name not in ('Linear', 'Linear Rec.709'):
            raise RuntimeError('Linear EXR is not in the required Rec.709 working space: ' + linear.colorspace_settings.name)
        width, height = linear.size
        pixels = array('f', [0]) * (width * height * 4)
        linear.pixels.foreach_get(pixels)
        result = write_scene_linear_plate(str(output) + '.scene-linear.rgba32f', width, height, pixels)
        result['intermediate'] = str(scratch)
        return result
    finally:
        bpy.data.images.remove(linear)


def load_material_pack(root):
    if root is None:
        return {}
    root = Path(root).resolve()
    manifest = root / 'manifest.json'
    if not manifest.exists():
        raise ValueError('Photographic material manifest is missing: ' + str(manifest))
    data = json.loads(manifest.read_text(encoding='utf-8-sig'))
    if data.get('schema') != 'mvm-photographic-materials-1':
        raise ValueError('Unsupported photographic material schema')
    result = {}
    for family, entry in data['materials'].items():
        copied = dict(entry)
        tile = copied.get('tileMeters', 1)
        if not isinstance(tile, (int, float)) or not math.isfinite(tile) or tile <= 0:
            raise ValueError('Material tile size must be positive metres')
        for key in ('diffuse', 'normal_gl', 'roughness', 'height'):
            if key not in copied:
                continue
            relative = copied[key]
            path = local_file(root, relative)
            expected = copied.get('sha256', {}).get(relative)
            if not expected or hashlib.sha256(path.read_bytes()).hexdigest().lower() != expected.lower():
                raise ValueError('Photographic material pin failed: ' + relative)
            copied[key] = str(path)
        result[family] = copied
    return result


def material_family(name, role):
    name = (name or '').lower()
    role = (role or '').lower()
    if role == 'character':
        if any(word in name for word in ('eyelash', 'eyebrow', 'hair')):
            return 'hair'
        if 'eye' in name:
            return 'eye'
        return 'character'
    if role == 'weapon':
        return 'weapon'
    if role != 'world':
        return None
    if any(word in name for word in ('metal', 'glass', 'poster', 'screen', 'water', 'sky', 'leaf', 'leaves', 'flower')):
        return None
    if any(word in name for word in ('grass', 'dirt', 'mud', 'soil', 'ground')):
        return 'ground'
    if any(word in name for word in ('plaster', 'stucco', 'wallpaint', 'paintedwall', 'wall_white')):
        return 'plaster'
    if any(word in name for word in ('wood', 'timber', 'plank', 'crate', 'beam')):
        return 'wood'
    if any(word in name for word in ('stone', 'rock', 'concrete', 'paver', 'brick', 'cobble')):
        return 'stone'
    return None


def progress(stage, **values):
    print('MVM_PHOTO_PROGRESS ' + json.dumps({'stage': stage, **values}), flush=True)


class Nodes:
    image_cache = {}
    def __init__(self, material):
        self.tree = material.node_tree
        self.nodes = self.tree.nodes
        self.links = self.tree.links

    def node(self, kind, label=''):
        node = self.nodes.new(kind)
        if label:
            node.label = label
        return node

    def connect(self, value, socket):
        if hasattr(value, 'is_output'):
            self.links.new(value, socket)
        else:
            socket.default_value = value

    def value(self, socket):
        return socket.links[0].from_socket if socket.is_linked else socket.default_value

    def math(self, operation, a, b=None, c=None):
        node = self.node('ShaderNodeMath')
        node.operation = operation
        self.connect(a, node.inputs[0])
        if b is not None:
            self.connect(b, node.inputs[1])
        if c is not None:
            self.connect(c, node.inputs[2])
        return node.outputs[0]

    def ramp(self, value, low, high):
        node = self.node('ShaderNodeMapRange')
        node.clamp = True
        node.interpolation_type = 'SMOOTHSTEP'
        self.connect(value, node.inputs['Value'])
        node.inputs['From Min'].default_value = low
        node.inputs['From Max'].default_value = high
        return node.outputs[0]

    def mix(self, factor, a, b):
        node = self.node('ShaderNodeMixRGB')
        self.connect(factor, node.inputs[0])
        self.connect(a, node.inputs[1])
        self.connect(b, node.inputs[2])
        return node.outputs[0]

    def image(self, path, colour, vector=None, box=False):
        import bpy
        node = self.node('ShaderNodeTexImage')
        # Separate images for colour/non-colour prevents a shared datablock from changing another node's colour space.
        key = (str(Path(path).resolve()), colour)
        image = self.image_cache.get(key)
        if image is None:
            image = bpy.data.images.load(str(path), check_existing=False)
            image.colorspace_settings.name = 'sRGB' if colour else 'Non-Color'
            self.image_cache[key] = image
        node.image = image
        node.interpolation = 'Linear'
        node.extension = 'REPEAT'
        if box:
            node.projection = 'BOX'
            node.projection_blend = .22
        if vector is not None:
            self.connect(vector, node.inputs['Vector'])
        return node.outputs['Color']


def _principled(material):
    if material.node_tree is None:
        return None
    return next((node for node in material.node_tree.nodes if node.type == 'BSDF_PRINCIPLED'), None)


def _character_material(material, family):
    bsdf = _principled(material)
    if bsdf is None:
        return False
    n = Nodes(material)
    if family == 'eye':
        bsdf.inputs['Roughness'].default_value = .18
        bsdf.inputs['IOR'].default_value = 1.38
        bsdf.inputs['Coat Weight'].default_value = .25
        bsdf.inputs['Coat Roughness'].default_value = .08
        return True
    if family == 'hair':
        # This retains the source hair mesh and alpha; it does not invent strands or substitute a skin material.
        if not bsdf.inputs['Roughness'].is_linked:
            bsdf.inputs['Roughness'].default_value = .5
        bsdf.inputs['Anisotropic'].default_value = .45
        bsdf.inputs['Sheen Weight'].default_value = .08
        return True
    colour = n.value(bsdf.inputs['Base Color'])
    separate = n.node('ShaderNodeSeparateColor', 'Authored warm-colour skin mask')
    separate.mode = 'RGB'
    n.connect(colour, separate.inputs[0])
    red, green, blue = (separate.outputs[x] for x in ('Red', 'Green', 'Blue'))
    rb = n.math('DIVIDE', n.math('SUBTRACT', red, blue), n.math('MAXIMUM', red, .001))
    gb = n.math('DIVIDE', n.math('SUBTRACT', green, blue), n.math('MAXIMUM', green, .001))
    rg = n.math('DIVIDE', n.math('SUBTRACT', red, green), n.math('MAXIMUM', red, .001))
    warm = n.math('MULTIPLY', n.ramp(rb, .08, .32), n.ramp(gb, .025, .18))
    warm = n.math('MULTIPLY', warm, n.ramp(rg, .015, .14))
    warm = n.math('MULTIPLY', warm, n.ramp(red, .004, .018))
    metal = n.value(bsdf.inputs['Metallic'])
    skin = n.math('MULTIPLY', warm, n.math('SUBTRACT', 1, n.ramp(metal, .08, .4)))
    cloth = n.math('SUBTRACT', 1, skin)
    geometry = n.node('ShaderNodeNewGeometry')
    micro = n.node('ShaderNodeTexNoise', 'Fine surface variation, in metres')
    n.connect(geometry.outputs['Position'], micro.inputs['Vector'])
    micro.inputs['Scale'].default_value = 2600
    micro.inputs['Detail'].default_value = 2
    low = n.node('ShaderNodeTexNoise', 'Broad roughness variation')
    n.connect(geometry.outputs['Position'], low.inputs['Vector'])
    low.inputs['Scale'].default_value = 65
    low.inputs['Detail'].default_value = 2
    pigment = n.node('ShaderNodeTexNoise', 'Subtle authored skin pigment variation')
    n.connect(geometry.outputs['Position'], pigment.inputs['Vector'])
    pigment.inputs['Scale'].default_value = 350
    pigment.inputs['Detail'].default_value = 2
    pigment_gain = n.math('ADD', .98, n.math('MULTIPLY', pigment.outputs['Fac'], .04))
    pigment_colour = n.node('ShaderNodeMixRGB', 'Skin-only pigment, within two percent')
    pigment_colour.blend_type = 'MULTIPLY'
    n.connect(skin, pigment_colour.inputs[0])
    n.connect(colour, pigment_colour.inputs[1])
    n.connect(pigment_gain, pigment_colour.inputs[2])
    n.connect(pigment_colour.outputs[0], bsdf.inputs['Base Color'])
    rough = n.math('ADD', .72, n.math('MULTIPLY', low.outputs['Fac'], .13))
    skin_rough = n.math('ADD', .4, n.math('MULTIPLY', micro.outputs['Fac'], .12))
    # ShaderNodeMixRGB returns a colour; roughness accepts its luminance and both inputs are scalar grey.
    n.connect(n.mix(skin, rough, skin_rough), bsdf.inputs['Roughness'])
    n.connect(n.math('MULTIPLY', skin, .16), bsdf.inputs['Subsurface Weight'])
    bsdf.inputs['Subsurface Radius'].default_value = (1.0, .45, .22)
    bsdf.inputs['Subsurface Scale'].default_value = .003
    bsdf.inputs['IOR'].default_value = 1.43
    bsdf.inputs['Specular IOR Level'].default_value = .32
    n.connect(n.math('MULTIPLY', cloth, .22), bsdf.inputs['Sheen Weight'])
    bsdf.inputs['Sheen Roughness'].default_value = .65
    wave = n.node('ShaderNodeTexWave', 'Subtle woven cloth relief')
    wave.wave_type = 'BANDS'
    wave.bands_direction = 'DIAGONAL'
    n.connect(geometry.outputs['Position'], wave.inputs['Vector'])
    wave.inputs['Scale'].default_value = 950
    wave.inputs['Distortion'].default_value = .12
    bump = n.node('ShaderNodeBump', 'Microscopic skin/fabric relief')
    n.connect(n.mix(skin, wave.outputs['Color'], micro.outputs['Fac']), bump.inputs['Height'])
    bump.inputs['Distance'].default_value = .00005
    bump.inputs['Strength'].default_value = .28
    if bsdf.inputs['Normal'].is_linked:
        n.connect(n.value(bsdf.inputs['Normal']), bump.inputs['Normal'])
    n.connect(bump.outputs['Normal'], bsdf.inputs['Normal'])
    return True


def _world_material(material, family, asset):
    bsdf = _principled(material)
    if bsdf is None:
        return False
    n = Nodes(material)
    position = n.node('ShaderNodeNewGeometry').outputs['Position']
    scale = n.node('ShaderNodeVectorMath')
    scale.operation = 'SCALE'
    n.connect(position, scale.inputs[0])
    scale.inputs[3].default_value = 1.0 / asset['tileMeters']
    vector = scale.outputs[0]
    original = n.value(bsdf.inputs['Base Color'])
    if 'diffuse' in asset:
        photograph = n.image(asset['diffuse'], True, vector, True)
        # Hue/saturation from the recognizable painted design; photographic luminance and fine colour variation.
        if family == 'plaster':
            tint = n.node('ShaderNodeMixRGB', 'Preserve the map paint colour')
            tint.blend_type = 'COLOR'
            tint.inputs[0].default_value = .9
            n.connect(photograph, tint.inputs[1])
            n.connect(original, tint.inputs[2])
            photograph = tint.outputs[0]
        source_name = str(material.get('mvmSourceName', material.name)).lower()
        amount = .32 if family == 'plaster' and 'brick' in source_name else .4 if family == 'plaster' else .72 if family != 'ground' else .82
        n.connect(n.mix(amount, original, photograph), bsdf.inputs['Base Color'])
    if 'roughness' in asset:
        source = n.image(asset['roughness'], False, vector, True)
        n.connect(n.math('MAXIMUM', source, .38 if family == 'wood' else .58), bsdf.inputs['Roughness'])
    bsdf.inputs['Specular IOR Level'].default_value = .42
    if 'height' in asset:
        height = n.image(asset['height'], False, vector, True)
    else:
        noise = n.node('ShaderNodeTexNoise', 'Conservative surface grain fallback')
        n.connect(position, noise.inputs['Vector'])
        noise.inputs['Scale'].default_value = 250 if family == 'wood' else 80
        height = noise.outputs['Fac']
    bump = n.node('ShaderNodeBump', 'Photographic surface relief')
    n.connect(height, bump.inputs['Height'])
    bump.inputs['Distance'].default_value = {'wood': .001, 'stone': .002, 'plaster': .0007, 'ground': .006}[family]
    bump.inputs['Strength'].default_value = .45
    if bsdf.inputs['Normal'].is_linked:
        n.connect(n.value(bsdf.inputs['Normal']), bump.inputs['Normal'])
    n.connect(bump.outputs['Normal'], bsdf.inputs['Normal'])
    if family in ('wood', 'stone'):
        bevel = n.node('ShaderNodeBevel', 'Small hard-surface edge highlights')
        bevel.samples = 2
        bevel.inputs['Radius'].default_value = .0006
        n.connect(bump.outputs['Normal'], bevel.inputs['Normal'])
        n.connect(bevel.outputs['Normal'], bsdf.inputs['Normal'])
    return True


def _weapon_material(material):
    bsdf = _principled(material)
    if bsdf is None:
        return False
    name = str(material.get('mvmSourceName', material.name)).lower()
    if not bsdf.inputs['Metallic'].is_linked and any(k in name for k in ('barrel', 'bolt', 'receiver', 'slide', 'metal')):
        bsdf.inputs['Metallic'].default_value = .85
    if not bsdf.inputs['Roughness'].is_linked:
        bsdf.inputs['Roughness'].default_value = .34
    return True


def configure_device(scene, requested):
    import bpy
    scene.render.engine = 'CYCLES'
    prefs = bpy.context.preferences.addons['cycles'].preferences
    if requested != 'cpu':
        for backend in ('OPTIX', 'CUDA'):
            try:
                prefs.compute_device_type = backend
                prefs.refresh_devices()
                selected = [device for device in prefs.devices if device.type == backend]
                if selected:
                    for device in prefs.devices:
                        device.use = device in selected
                    scene.cycles.device = 'GPU'
                    return {'backend': backend, 'devices': [d.name for d in selected], 'hardwareAccelerated': True}
            except (TypeError, RuntimeError):
                pass
        if requested == 'gpu':
            raise RuntimeError('No supported Cycles GPU device was available')
    scene.cycles.device = 'CPU'
    return {'backend': 'CPU', 'devices': ['CPU'], 'hardwareAccelerated': False}


def configure_scene(data, output, requested_device, sample_override):
    import bpy
    from mathutils import Matrix, Vector
    scene = bpy.context.scene
    device = configure_device(scene, requested_device)
    scene.render.resolution_x = data['render']['width']
    scene.render.resolution_y = data['render']['height']
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = 'PNG'
    scene.render.image_settings.color_mode = 'RGBA'
    scene.render.image_settings.color_depth = '8'
    scene.render.filepath = str(output)
    scene.render.film_transparent = False
    scene.render.use_persistent_data = False
    scene.cycles.samples = sample_override or data['render']['samples']
    scene.cycles.seed = data['render'].get('seed', 42)
    scene.cycles.use_denoising = True
    scene.cycles.use_adaptive_sampling = True
    scene.cycles.adaptive_threshold = .02
    scene.cycles.adaptive_min_samples = min(16, scene.cycles.samples)
    scene.cycles.max_bounces = 8
    scene.cycles.diffuse_bounces = 3
    scene.cycles.glossy_bounces = 4
    scene.cycles.transmission_bounces = 6
    scene.cycles.transparent_max_bounces = 12
    scene.cycles.sample_clamp_indirect = 8
    scene.view_settings.view_transform = 'AgX'
    # This RNA enum is dynamic: its static enum_items list can be empty even though the look is supported.
    for look in ('AgX - Medium High Contrast', 'Medium High Contrast'):
        try:
            scene.view_settings.look = look
            break
        except TypeError:
            pass
    scene.view_settings.exposure = data.get('photographic', {}).get('exposure', 0)
    camera_data = bpy.data.cameras.new('MVM photographic camera')
    camera = bpy.data.objects.new('MVM photographic camera', camera_data)
    scene.collection.objects.link(camera)
    source = data['camera']
    forward = Vector(source['forward']).normalized()
    up = Vector(source['up']).normalized()
    right = forward.cross(up).normalized()
    up = right.cross(forward).normalized()
    camera.matrix_world = Matrix((right, up, -forward)).transposed().to_4x4()
    camera.location = source['position']
    camera_data.sensor_fit = 'HORIZONTAL'
    camera_data.sensor_width = 36
    camera_data.lens = 36 / (2 * math.tan(math.radians(source['horizontalFovDegrees']) / 2))
    camera_data.clip_start = .005
    camera_data.clip_end = 5000
    focus_distance = source.get('focusDistanceMeters', source.get('focusDistance', 0))
    if not data['render'].get('nativeFinish', False) and source.get('depthOfField', focus_distance > 0) and focus_distance > 0:
        camera_data.dof.use_dof = True
        camera_data.dof.focus_distance = focus_distance
        camera_data.dof.aperture_fstop = max(1, source.get('fStop', 5.6))
    scene.camera = camera
    lighting = data.get('lighting', {})
    toward = Vector(lighting.get('towardSun', [.35, -.5, .8])).normalized()
    sun_data = bpy.data.lights.new('MVM photographic sun', 'SUN')
    sun = bpy.data.objects.new('MVM photographic sun', sun_data)
    scene.collection.objects.link(sun)
    sun.rotation_euler = (-toward).to_track_quat('-Z', 'Y').to_euler()
    sun_data.energy = float(lighting.get('sunStrength', 3))
    sun_data.angle = math.radians(max(.3, min(float(lighting.get('sunAngularSizeDegrees', .7)), 12)))
    sun_data.color = sun_rgb(lighting)
    world = bpy.data.worlds.new('MVM photographic sky')
    scene.world = world
    with warnings.catch_warnings():
        warnings.simplefilter('ignore', DeprecationWarning)
        world.use_nodes = True
    tree = world.node_tree
    sky = tree.nodes.new('ShaderNodeTexSky')
    sky_types = [item.identifier for item in sky.bl_rna.properties['sky_type'].enum_items]
    sky.sky_type = 'MULTIPLE_SCATTERING' if 'MULTIPLE_SCATTERING' in sky_types else 'NISHITA'
    sky.sun_disc = False
    sky.sun_elevation = math.asin(max(-1, min(toward.z, 1)))
    sky.sun_rotation = math.atan2(toward.y, toward.x)
    background = tree.nodes.get('Background')
    background.inputs['Strength'].default_value = float(lighting.get('skyStrength', .5))
    tree.links.new(sky.outputs['Color'], background.inputs['Color'])
    fill_power = float(lighting.get('cameraFillPower', 0))
    if fill_power > 0:
        fill_data = bpy.data.lights.new('MVM authored camera fill', 'AREA')
        fill_data.energy = fill_power
        if hasattr(fill_data, 'normalize'):
            fill_data.normalize = True
        fill_data.shape = 'DISK'
        fill_data.size = 3
        fill_data.color = (1, .92, .82)
        fill = bpy.data.objects.new('MVM authored camera fill', fill_data)
        scene.collection.objects.link(fill)
        origin = Vector(source['position'])
        fill.location = origin + right * 1.5 + up * 1.5 + forward
        target = origin + forward * 3
        fill.rotation_euler = (target - fill.location).to_track_quat('-Z', 'Y').to_euler()
    return device


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('scene', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--samples', type=int)
    parser.add_argument('--materials', type=Path)
    parser.add_argument('--device', choices=('auto', 'gpu', 'cpu'), default='auto')
    args = parser.parse_args(argv)
    root = args.scene.resolve()
    output = args.output.resolve()
    if output.exists():
        raise FileExistsError('Photographic output must be new: ' + str(output))
    data = json.loads((root / 'scene.json').read_text(encoding='utf-8-sig'))
    validate_scene(data)
    native_finish = data['render'].get('nativeFinish', False)
    if native_finish and Path(str(output) + '.scene-linear.rgba32f').exists():
        raise FileExistsError('Photographic linear plate must be new: ' + str(output))
    if args.samples is not None and not 1 <= args.samples <= 65536:
        raise ValueError('Samples must be between 1 and 65536')
    gltf = json.loads((root / 'scene.gltf').read_text(encoding='utf-8-sig'))
    for block in ('buffers', 'images'):
        for entry in gltf.get(block, []):
            uri = entry.get('uri')
            if uri and not uri.startswith('data:'):
                if not local_file(root, uri).is_file():
                    raise ValueError('Exported glTF asset is missing: ' + uri)
    material_root = args.materials or data.get('photographicMaterials')
    materials = load_material_pack(material_root)
    import bpy
    began = time.monotonic()
    progress('importing')
    bpy.ops.object.select_all(action='SELECT')
    bpy.ops.object.delete(use_global=False)
    bpy.ops.import_scene.gltf(filepath=str(root / 'scene.gltf'))
    summary = {}
    changed = []
    for material in bpy.data.materials:
        if material.users == 0 or material.node_tree is None:
            continue
        name = str(material.get('mvmSourceName', material.name))
        role = str(material.get('mvmRole', 'world'))
        family = material_family(name, role)
        applied = False
        if family in ('character', 'hair', 'eye'):
            applied = _character_material(material, family)
        elif family == 'weapon':
            applied = _weapon_material(material)
        elif family in materials:
            applied = _world_material(material, family, materials[family])
        key = family if applied else 'retained'
        summary[key] = summary.get(key, 0) + 1
        if applied:
            changed.append({'name': name, 'role': role, 'family': family})
    device = configure_scene(data, output, args.device, args.samples)
    output.parent.mkdir(parents=True, exist_ok=True)
    progress('rendering', sample=0, total=bpy.context.scene.cycles.samples, device=device)
    last_sample = [-1]
    def render_stats(*stats):
        text = ' '.join(str(item) for item in stats)
        match = re.search(r'Sample\s+(\d+)\s*/\s*(\d+)', text, re.IGNORECASE)
        if match and int(match[1]) != last_sample[0]:
            last_sample[0] = int(match[1])
            progress('rendering', sample=int(match[1]), total=int(match[2]))
    bpy.app.handlers.render_stats.append(render_stats)
    try:
        bpy.ops.render.render(write_still=True)
    finally:
        bpy.app.handlers.render_stats.remove(render_stats)
    if not output.is_file() or output.stat().st_size == 0:
        raise RuntimeError('Cycles completed without a PNG')
    linear_plate = save_scene_linear_plate(bpy.context.scene, root, output) if native_finish else None
    receipt = {'schema': 'mvm-photographic-render-1', 'status': 'complete', 'complete': True, 'output': str(output),
               'blenderVersion': bpy.app.version_string, 'device': device,
               'samples': bpy.context.scene.cycles.samples, 'seconds': time.monotonic() - began,
               'colourManagement': {'view': bpy.context.scene.view_settings.view_transform,
                                    'look': bpy.context.scene.view_settings.look,
                                    'exposure': bpy.context.scene.view_settings.exposure},
               'lighting': {'sunStrength': float(data.get('lighting', {}).get('sunStrength', 3)),
                            'skyStrength': float(data.get('lighting', {}).get('skyStrength', .5)),
                            'cameraFillPower': float(data.get('lighting', {}).get('cameraFillPower', 0)),
                            'cameraFillEnabled': float(data.get('lighting', {}).get('cameraFillPower', 0)) > 0,
                            'cameraFillUnits': 'watts',
                            'cameraFillSizeMeters': 3,
                            'cameraFillShape': 'DISK',
                            'cameraFillAuthored': True},
               'width': bpy.context.scene.render.resolution_x, 'height': bpy.context.scene.render.resolution_y,
               'materialSummary': summary, 'changedMaterials': changed,
               'rendererScriptSha256': hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
               'materialPackSha256': hashlib.sha256((Path(material_root) / 'manifest.json').read_bytes()).hexdigest() if material_root else None,
               'sceneSha256': hashlib.sha256((root / 'scene.json').read_bytes()).hexdigest(),
               'outputSha256': hashlib.sha256(output.read_bytes()).hexdigest(),
               'artTreatment': {'skinMask': 'authored warm-albedo/nonmetal heuristic; not a native Ares mask',
                                'skinScattering': 'Cycles Principled subsurface, 3 mm scale',
                                'skinPigment': 'Authored skin-only variation within plus/minus two percent',
                                'surfaceScale': 'metres; photographic tile scale is authored',
                                'sourceGeometryChanged': False,
                                'limits': ['Original face/hair geometry remains stylized',
                                           'No claim of native Ares shader parity or fully photoreal asset replacement']}}
    if 'sunRgb' in data.get('lighting', {}):
        receipt['lighting']['sunRgb'] = list(sun_rgb(data['lighting']))
    if native_finish:
        receipt.update({'nativeFinishRequired': True, 'sceneLinearPlate': linear_plate,
                        'outputRole': 'debug AgX preview; native finish must consume the ungraded linear plate',
                        'cyclesDepthOfField': False})
    output.with_suffix(output.suffix + '.photographic.json').write_text(json.dumps(receipt, indent=2), encoding='utf-8')
    progress('complete', output=str(output), seconds=receipt['seconds'])
    return receipt


if __name__ == '__main__':
    arguments = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else sys.argv[1:]
    main(arguments)
