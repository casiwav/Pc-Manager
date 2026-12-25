"""The nave: one bay of a gothic church (right half) and its end wall, modelled from a few measurements.

Everything is built in metres, z up, the nave runs along +y. `church()` puts the whole building together for
renders and for the reflection map; `half_bay()` and `end_wall()` are the two pieces the website repeats.
"""
import bpy, math
from mathutils import Vector

W, L = 4.5, 6.0                 # half width of the nave, length of a bay
SPRING, APEX = 10.6, 16.4       # where the vault starts and ends
AISLE = 8.6
BAYS = 10


def pointed(span, k=1.0, n=14, height=None):
    """Points of a pointed arch over [0, span], from left to right. k: radius in spans (1 = equilateral)."""
    r = span*k; top = math.sqrt(r*r - (r - span/2)**2); s = 1 if height is None else height/top
    a1 = math.asin(top/r); left = [(r - r*math.cos(a1*i/n), r*math.sin(a1*i/n)*s) for i in range(n + 1)]
    return left + [(span - x, y) for x, y in reversed(left[:-1])]


def height_at(x, span, height, k=1.0):
    x = min(x, span - x); r = span*k; top = math.sqrt(r*r - (r - span/2)**2)
    return math.sqrt(max(0, r*r - (r - x)**2))*height/top


def material(name, make):
    m = bpy.data.materials.get(name)
    if not m:
        m = bpy.data.materials.new(name); m.use_nodes = True; make(m.node_tree)
    return m


def principled(color, rough, metal):
    def make(t):
        b = next(n for n in t.nodes if n.type == 'BSDF_PRINCIPLED')
        b.inputs['Base Color'].default_value = (*color, 1); b.inputs['Roughness'].default_value = rough; b.inputs['Metallic'].default_value = metal
    return make


def glow(strength):
    def make(t):
        t.nodes.clear(); e = t.nodes.new('ShaderNodeEmission'); o = t.nodes.new('ShaderNodeOutputMaterial')
        e.inputs[0].default_value = (.86, .93, 1, 1); e.inputs[1].default_value = strength; t.links.new(e.outputs[0], o.inputs[0])
    return make


STONE = lambda: material('stone', principled((.075, .078, .082), .42, 0))
CHROME = lambda: material('chrome', principled((.86, .88, .9), .1, 1))
MERCURY = lambda: material('mercury', principled((.8, .82, .84), .02, 1))
SIDE = lambda: material('light_right', glow(9))
LEFT = lambda: material('light_left', glow(9))
END = lambda: material('light_end', glow(16))
BACK = lambda: material('light_back', glow(8))


def link(o): bpy.context.scene.collection.objects.link(o); return o


def to_mesh(o):
    dg = bpy.context.evaluated_depsgraph_get(); me = bpy.data.meshes.new_from_object(o.evaluated_get(dg)); new = link(bpy.data.objects.new(o.name, me)); new.matrix_world = o.matrix_world
    bpy.data.objects.remove(o); return new


def tube(points, r, mat, res=2, cyclic=False):
    c = bpy.data.curves.new('tube', 'CURVE'); c.dimensions = '3D'; c.bevel_depth = r; c.bevel_resolution = res; c.use_fill_caps = True
    s = c.splines.new('POLY'); s.points.add(len(points) - 1); s.use_cyclic_u = cyclic
    for p, q in zip(s.points, points): p.co = (*q, 1)
    c.materials.append(mat); o = to_mesh(link(bpy.data.objects.new('tube', c)))
    for f in o.data.polygons: f.use_smooth = True
    return o


def slab(outline, holes, depth, bevel, mat, place):
    """A flat piece with holes, drawn in 2D and given a thickness; `place` maps (u, v, w) to the room."""
    c = bpy.data.curves.new('slab', 'CURVE'); c.dimensions = '2D'; c.fill_mode = 'BOTH'; c.extrude = depth/2 - bevel; c.bevel_depth = bevel; c.bevel_resolution = 0; c.offset = -bevel
    for ring in [outline, *holes]:
        s = c.splines.new('POLY'); s.points.add(len(ring) - 1); s.use_cyclic_u = True
        for p, q in zip(s.points, ring): p.co = (*q, 0, 1)
    c.materials.append(mat); o = to_mesh(link(bpy.data.objects.new('slab', c)))
    for v in o.data.vertices: v.co = place(*v.co)
    o.data.update(); return o


def sheet(corners, mat):
    me = bpy.data.meshes.new('sheet'); me.from_pydata(corners, [], [range(len(corners))]); me.materials.append(mat); return link(bpy.data.objects.new('sheet', me))


def lathe(profile, center, mat, n=24, turn=0):
    vs, fs = [], []
    for r, z in profile: vs += [(center[0] + r*math.cos(turn + 2*math.pi*i/n), center[1] + r*math.sin(turn + 2*math.pi*i/n), z) for i in range(n)]
    for j in range(len(profile) - 1): fs += [(j*n + i, j*n + (i + 1) % n, (j + 1)*n + (i + 1) % n, (j + 1)*n + i) for i in range(n)]
    me = bpy.data.meshes.new('lathe'); me.from_pydata(vs, [], fs); me.materials.append(mat); o = link(bpy.data.objects.new('lathe', me))
    return o


def lancet(x, z, w, h, k=1.15, n=9):
    """Outline of a tall pointed window, foot at z, total height h."""
    a = pointed(w, k, n); top = max(y for _, y in a)
    return [(x, z)] + [(x + u, z + h - top + v) for u, v in a] + [(x + w, z)]


def ring(cx, cz, r, n=28): return [(cx + r*math.cos(2*math.pi*i/n), cz + r*math.sin(2*math.pi*i/n)) for i in range(n)]


def rib(path, r, side):
    """A strong roll with a thin one on each side."""
    out = [tube(path, r, CHROME(), 3)]
    for s in (-1, 1): out.append(tube([Vector(p) + Vector(side)*s*r*1.35 + Vector((0, 0, r*.75)) for p in path], r*.45, STONE(), 2))
    return out


def outward(o):
    """Turns a closed piece the right way round (mirrored placements come out inside out)."""
    me = o.data; mid = sum((v.co for v in me.vertices), Vector())/len(me.vertices); s = 0
    for f in me.polygons: s += (f.center - mid).dot(f.normal)*f.area
    if s < 0: me.flip_normals()
    return o


def join(objs, name):
    for o in objs:
        if not o.name.startswith(('web', 'sheet')): outward(o)
    bpy.ops.object.select_all(action='DESELECT')
    for o in objs: o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]; bpy.ops.object.join(); o = bpy.context.object; o.name = name; o.data.name = name
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True); return o


def pier(x, y):
    out = [lathe([(.95, 0), (.95, .35), (.86, .42), (.86, .8), (.74, .95), (.62, 1.0), (.5, 1.06), (.5, 5.0), (.56, 5.04), (.72, 5.3), (.76, 5.32), (.76, 5.46), (.6, 5.5)], (x, y), STONE(), 8, math.pi/8)]
    for i in range(8):
        a = i*math.pi/4; r = .15 if i % 2 == 0 else .085; d = .56 if i % 2 == 0 else .5
        out.append(tube([(x + d*math.cos(a), y + d*math.sin(a), 1.0), (x + d*math.cos(a), y + d*math.sin(a), 5.06)], r, CHROME() if i % 2 == 0 else STONE(), 3 if i % 2 == 0 else 2))
    return out


def half_bay():
    """x > 0, y from 0 to L, with the pier at y = 0."""
    out, light = pier(W, 0), []
    wall = lambda x: (lambda u, v, w: Vector((x + w, u, v)))
    # arcade, passage and clerestory in one wall; its top follows the vault
    gap = .62; arch = lancet(gap, 0, L - 2*gap, 9.1, 1.0, 16); arch[0] = (gap, 5.3); arch[-1] = (L - gap, 5.3)
    top = [(u, SPRING + v) for u, v in pointed(L, 1.0, 14, APEX - SPRING - .35)]
    outline = [(0, 5.3), *arch, (L, 5.3), *reversed(top)]
    holes = [lancet(1.35, 10.75, 1.45, 3.4), lancet(3.2, 10.75, 1.45, 3.4), ring(3, 14.45, .52)]
    out.append(slab(outline, holes, .55, .07, STONE(), wall(W + .1)))
    light.append(sheet([(W + .3, .9, 10.5), (W + .3, 5.1, 10.5), (W + .3, 5.1, 15.2), (W + .3, .9, 15.2)], SIDE()))
    # rolls around the arcade arch, string courses, window frames
    a = [(W - .2, u, v) for u, v in lancet(gap - .02, 5.3, L - 2*gap + .04, 3.84, 1.0, 18)[1:-1]]; out.append(tube(a, .11, CHROME(), 3))
    a = [(W - .24, u, v) for u, v in lancet(gap - .3, 5.3, L - 2*gap + .6, 4.35, 1.0, 18)[1:-1]]; out.append(tube(a, .06, STONE(), 2))
    for z, r in ((9.95, .09), (10.25, .05)): out.append(tube([(W - .2, 0, z), (W - .2, L, z)], r, CHROME() if r > .08 else STONE(), 2))
    for h in holes[:2]: out.append(tube([(W - .17, u, v) for u, v in h], .045, CHROME(), 2, True))
    out.append(tube([(W - .17, u, v) for u, v in holes[2]], .05, CHROME(), 2, True))
    # shafts from the capital to the vault
    for dy, r, m in ((0, .15, CHROME()), (-.2, .07, STONE()), (.2, .07, STONE())): out.append(tube([(W - .3, dy, 5.45), (W - .3, dy, SPRING - .15)], r, m, 3))
    out.append(lathe([(.16, SPRING - .5), (.2, SPRING - .42), (.32, SPRING - .16), (.33, SPRING - .02), (.2, SPRING)], (W - .3, 0), CHROME(), 12))
    # vault: the higher of two pointed barrels
    nx, ny, H = 14, 28, APEX - SPRING; vs, fs = [], []
    for i in range(nx + 1):
        for j in range(ny + 1):
            x, y = W*i/nx, L*j/ny; vs.append((x, y, SPRING + max(height_at(x + W, 2*W, H), height_at(y, L, H)) + .06))
    for i in range(nx): fs += [(i*(ny + 1) + j, i*(ny + 1) + j + 1, (i + 1)*(ny + 1) + j + 1, (i + 1)*(ny + 1) + j) for j in range(ny)]
    me = bpy.data.meshes.new('web'); me.from_pydata(vs, [], fs); me.materials.append(STONE()); o = link(bpy.data.objects.new('web', me)); out.append(o)
    for f in me.polygons: f.use_smooth = True
    cross = [(u - W, 0, SPRING + v) for u, v in pointed(2*W, 1.0, 22, H)]; out += rib([p for p in cross if p[0] >= -1e-6 and p[0] < W - .1], .17, (0, 1, 0))
    for flip in (0, 1):
        path = []
        for i in range(19):
            q = i/18; x = W*.965*(1 - q); hx = height_at(x + W, 2*W, H)
            lo, hi = 0., L/2
            for _ in range(30):
                mid = (lo + hi)/2; lo, hi = (mid, hi) if height_at(mid, L, H) < hx else (lo, mid)
            path.append((x, L - lo if flip else lo, SPRING + hx))
        d = Vector(path[-1]) - Vector(path[0]); out += rib(path, .12, Vector((d.y, -d.x, 0)).normalized())
    out.append(tube([(0, 0, APEX), (0, L, APEX)], .07, CHROME(), 2))
    out.append(lathe([(0, APEX - .42), (.12, APEX - .34), (.3, APEX - .2), (.34, APEX - .06), (.2, APEX)], (0, L/2), CHROME(), 12))
    # aisle: outer wall with two tall windows, half arch across, ceiling
    hs = [lancet(1.05, 1.9, 1.5, 5.9), lancet(3.45, 1.9, 1.5, 5.9)]
    out.append(slab([(0, 0), (L, 0), (L, 9.4), (0, 9.4)], hs, .5, .07, STONE(), wall(AISLE)))
    light.append(sheet([(AISLE + .2, .8, 1.7), (AISLE + .2, 5.2, 1.7), (AISLE + .2, 5.2, 8.1), (AISLE + .2, .8, 8.1)], SIDE()))
    for h in hs: out.append(tube([(AISLE - .27, u, v) for u, v in h], .06, CHROME(), 2, True))
    a = [(W + .3 + u, 0, 5.4 + v) for u, v in pointed(AISLE - W - .4, 1.0, 10)]; out += rib(a, .11, (0, 1, 0))
    out.append(tube([(AISLE - .3, 0, 0), (AISLE - .3, 0, 5.6)], .13, CHROME(), 2))
    vs, fs = [], []; span = AISLE - W + .3
    for i in range(11):
        for j in range(17): x, y = span*i/10, L*j/16; vs.append((W - .1 + x, y, 5.5 + max(height_at(x, span, 3.6), height_at(y, L, 3.6))))
    for i in range(10): fs += [(i*17 + j, i*17 + j + 1, (i + 1)*17 + j + 1, (i + 1)*17 + j) for j in range(16)]
    me = bpy.data.meshes.new('web'); me.from_pydata(vs, [], fs); me.materials.append(STONE()); out.append(link(bpy.data.objects.new('web', me)))
    for f in me.polygons: f.use_smooth = True
    return join(out, 'bay'), light


def petal(cx, cz, a, r0, r1, w, n=7):
    """A teardrop between two radii, pointing at the centre."""
    c = r1 - w; pts = [(r0, 0)] + [(c + w*math.cos(t), w*math.sin(t)) for t in [(-100 + 200*i/(2*n))*math.pi/180 for i in range(2*n + 1)]]
    return [(cx + x*math.cos(a) - y*math.sin(a), cz + x*math.sin(a) + y*math.cos(a)) for x, y in pts]


ROSE = 10.6


def end_wall():
    """At y = 0, looking towards -y: a rose window over five lancets."""
    place = lambda u, v, w: Vector((u, w, v)); full = AISLE + .3
    top = [(u - W, SPRING + v) for u, v in pointed(2*W, 1.0, 16, APEX - SPRING + .3)]
    outline = [(-full, 0), (full, 0), (full, 9.4), (W, 9.4), *reversed(top), (-W, 9.4), (-full, 9.4)]
    holes = [ring(0, ROSE, .42)]
    for i in range(12):
        a = i*math.pi/6 + math.pi/12; holes.append(petal(0, ROSE, a, .72, 2.35, .43))
        b = i*math.pi/6; holes.append(ring(2.62*math.cos(b), ROSE + 2.62*math.sin(b), .36, 18))
    holes += [lancet(-3.35 + i*1.4, 1.6, 1.1, 4.4 + (.9 if i == 2 else .45 if i in (1, 3) else 0)) for i in range(5)]
    out = [slab(outline, holes, .5, .06, STONE(), place)]
    out += [tube([(u, -.27, v) for u, v in ring(0, ROSE, 3.16, 64)], .13, CHROME(), 3, True), tube([(u, -.27, v) for u, v in ring(0, ROSE, .52, 32)], .05, CHROME(), 2, True)]
    out += [tube([(u, -.27, v) for u, v in h], .045, CHROME(), 2, True) for h in holes[1:]]
    light = [sheet([(-3.8, .34, 1.3), (3.8, .34, 1.3), (3.8, .34, 14), (-3.8, .34, 14)], END())]
    return join(out, 'end'), light


def church(bays=BAYS):
    """The whole building, standing in mercury. Returns the pieces that were modelled."""
    bay, light = half_bay(); end, back = end_wall(); all_lights = []
    def copy(o, loc=(0, 0, 0), scale=(1, 1, 1), mat=None):
        c = link(bpy.data.objects.new(o.name + '_copy', o.data)); c.location = loc; c.scale = scale
        if mat: c.material_slots[0].link = 'OBJECT'; c.material_slots[0].material = mat
        return c
    for i in range(bays):
        for s in (1, -1):
            for o in (bay, *light):
                if i == 0 and s == 1: continue
                copy(o, (0, i*L, 0), (s, 1, 1), LEFT() if s < 0 and o is not bay else None)
    copy(end, (0, bays*L, 0)).name = 'far'; copy(back[0], (0, bays*L, 0)); end.rotation_euler.z = back[0].rotation_euler.z = math.pi
    back[0].material_slots[0].link = 'OBJECT'; back[0].material_slots[0].material = BACK()
    m = 14; sheet([(-m, -m, 0), (m, -m, 0), (m, bays*L + m, 0), (-m, bays*L + m, 0)], MERCURY())
    return bay, end


def gpu(samples, denoise=True):
    s = bpy.context.scene; s.render.engine = 'CYCLES'; p = bpy.context.preferences.addons['cycles'].preferences; p.compute_device_type = 'OPTIX'; p.get_devices()
    for d in p.devices: d.use = d.type == 'OPTIX'
    s.cycles.device = 'GPU'; s.cycles.samples = samples; s.cycles.use_denoising = denoise; s.cycles.use_adaptive_sampling = True; s.cycles.adaptive_threshold = .02
    s.world = s.world or bpy.data.worlds.new('w'); s.world.use_nodes = True; bg = s.world.node_tree.nodes.get('Background')
    if bg: bg.inputs[1].default_value = 0
    return s


def clear(): bpy.ops.wm.read_factory_settings(use_empty=True)
