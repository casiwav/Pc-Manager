"""blender -b --python bake.py -- <out folder> <bay|end|env>

Bakes how much light each window group throws on the bay and on the end wall (right windows, left windows, end
windows: three grey pictures, so the page can mix and colour them live) and renders the reflection map.
"""
import sys, bpy, math, os
import numpy as np
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from nave import *
out, what = sys.argv[-2:]
GROUPS = {'right': ['light_right'], 'left': ['light_left'], 'end': ['light_end', 'light_back']}


def power(names):
    for m, p in (('light_right', 9), ('light_left', 9), ('light_end', 16), ('light_back', 8)):
        m = bpy.data.materials[m]; next(n for n in m.node_tree.nodes if n.type == 'EMISSION').inputs[1].default_value = p if m.name in names else 0


def pack(o):
    """One unwrapped layout per object, and flat grey stone everywhere: the page adds the reflections."""
    o.data = o.data.copy(); bpy.ops.object.select_all(action='DESELECT'); o.select_set(True); bpy.context.view_layer.objects.active = o
    while o.data.uv_layers: o.data.uv_layers.remove(o.data.uv_layers[0])
    o.data.uv_layers.new(name='light')
    bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=.0012, area_weight=0, correct_aspect=True, scale_to_bounds=False)
    bpy.ops.uv.select_all(action='SELECT'); bpy.ops.uv.average_islands_scale(); bpy.ops.uv.pack_islands(rotate=True, margin=.0008, shape_method='CONCAVE')
    bpy.ops.object.mode_set(mode='OBJECT')


def export(o, path):
    """16 bytes a corner: position (3 x int16), spare, normal (3 x int8), material, uv (2 x uint16)."""
    me = o.data; me.calc_loop_triangles(); n = len(me.loops)
    co = np.empty(len(me.vertices)*3, 'f'); me.vertices.foreach_get('co', co); co = co.reshape(-1, 3)
    vi = np.empty(n, 'i'); me.loops.foreach_get('vertex_index', vi); no = np.empty(n*3, 'f'); me.corner_normals.foreach_get('vector', no); no = no.reshape(-1, 3)
    uv = np.empty(n*2, 'f'); me.uv_layers['light'].data.foreach_get('uv', uv); uv = uv.reshape(-1, 2)
    kind = {'stone': 0, 'chrome': 1, 'glass': 2, 'spin': 3}; mats = [kind.get(m.name.split('.')[0], 0) for m in me.materials]
    mi = np.empty(len(me.polygons), 'i'); me.polygons.foreach_get('material_index', mi); lt = np.empty(len(me.polygons), 'i'); me.polygons.foreach_get('loop_total', lt)
    mat = np.repeat(np.array(mats)[mi], lt); lo, hi = co.min(0), co.max(0); mid, half = (lo + hi)/2, (hi - lo).max()/2
    v = np.zeros(n, dtype=[('p', '<i2', 3), ('s', '<i2'), ('n', 'i1', 3), ('m', 'i1'), ('t', '<u2', 2)])
    p = (co[vi] - mid)/half; gl = lambda a: np.stack([a[:, 0], a[:, 2], -a[:, 1]], 1)      # z up -> y up
    v['p'] = np.round(gl(p)*32767); v['n'] = np.round(gl(no)*127); v['m'] = mat; v['t'] = np.round(np.clip(uv, 0, 1)*65535)
    if 'shade' in me.attributes: s = np.empty(n*4, 'f'); me.attributes['shade'].data.foreach_get('color', s); v['s'] = np.round(np.clip(s.reshape(-1, 4)[:, 0], 0, 1)*32767)
    raw, index = np.unique(v.view('V16'), return_inverse=True); tri = np.empty(len(me.loop_triangles)*3, 'i'); me.loop_triangles.foreach_get('loops', tri)
    index = index.reshape(-1)[tri].astype('<u2' if len(raw) < 65536 else '<u4'); m = gl(mid[None])[0]
    # draw in an order that reuses corners: sorted by first use
    with open(path, 'wb') as f: f.write(np.array([len(raw), len(index), index.itemsize, 0], '<u4').tobytes() + np.array([*m, half], '<f4').tobytes() + raw.tobytes() + index.tobytes())
    print('MESH', path, len(raw), 'corners', len(index)//3, 'triangles', os.path.getsize(path)//1024, 'KB')


if __name__ == '__main__':
    clear(); bay, end = church(); s = gpu(256, False)
    if what == 'env':
        s.cycles.use_denoising = True; c = bpy.data.cameras.new('c'); c.type = 'PANO'; c.panorama_type = 'EQUIRECTANGULAR'; o = link(bpy.data.objects.new('c', c))
        o.location = (0, 27.2, 2.3); o.rotation_euler = (math.pi/2, 0, 0); s.camera = o; s.render.resolution_x, s.render.resolution_y = 2048, 1024; s.render.resolution_percentage = 100
        s.render.image_settings.file_format = 'OPEN_EXR'; s.render.filepath = f'{out}/env.exr'; bpy.ops.render.render(write_still=True); sys.exit()
    if what == 'bay':
        o = link(bpy.data.objects.new('target', bay.data)); o.location = (0, 5*L, 0)
        old = [c for c in bpy.data.objects if c.name.startswith('bay_copy') and abs(c.location.y - 5*L) < .1 and c.scale.x > 0]
        for c in old: bpy.data.objects.remove(c)
        size = 2048
    else: o = bpy.data.objects['far']; size = 1024
    pack(o); export(o, f'{out}/{what}.bin'); o.data.materials.clear(); stone = STONE().copy(); o.data.materials.append(stone)
    for p in o.data.polygons: p.material_index = 0
    s.cycles.caustics_reflective = False; s.cycles.samples = 384; s.cycles.max_bounces = 6; s.cycles.sample_clamp_indirect = 4
    b = s.render.bake; b.use_pass_direct = b.use_pass_indirect = True; b.use_pass_color = False; b.margin = 6; b.margin_type = 'EXTEND'
    for g, names in GROUPS.items():
        power(names); img = bpy.data.images.new(g, size, size, float_buffer=True, is_data=True); t = stone.node_tree; n = t.nodes.new('ShaderNodeTexImage'); n.image = img; t.nodes.active = n
        for x in t.nodes: x.select = x == n
        bpy.ops.object.select_all(action='DESELECT'); o.select_set(True); bpy.context.view_layer.objects.active = o
        bpy.ops.object.bake(type='DIFFUSE'); a = np.empty(size*size*4, 'f'); img.pixels.foreach_get(a); a = a.reshape(size, size, 4)
        np.save(f'{out}/{what}-{g}.npy', a[::-1, :, 1].astype('f2')); print('BAKED', what, g, 'used', float((a[..., 3] > 0).mean()), float((a[..., 1] > 1e-4).mean()), float(a[..., 1].mean()), float(np.percentile(a[..., 1], 99)))
