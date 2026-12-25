"""blender -b --python relics.py -- <out folder> <build|look>

The chrome pieces, one per chapter of the page, about two metres tall and facing -y. A click spins them, so the back is finished like the front.
Materials: chrome, stone (dark metal), glass (uv.x says which colour), spin (chrome that turns by itself).
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from nave import *
from mathutils import Matrix

SPIN = lambda: material('spin', principled((.86, .88, .9), .1, 1))
GLASS = lambda: material('glass', principled((.3, .32, .34), .05, 0))
DARK = lambda: material('stone', principled((.075, .078, .082), .42, 0))
front = lambda y=0: (lambda u, v, w: Vector((u, w + y, v)))
cos, sin, pi = math.cos, math.sin, math.pi


def bezier(points, n=10):
    """Closed outline from (x, y, corner?) points: smooth through round ones, sharp at corners."""
    out = []; m = len(points)
    def tangent(i):
        a, b = points[i - 1], points[(i + 1) % m]; return ((b[0] - a[0])/2, (b[1] - a[1])/2)
    for i in range(m):
        p, q = points[i], points[(i + 1) % m]; tp = (0, 0) if len(p) > 2 else tangent(i); tq = (0, 0) if len(q) > 2 else tangent((i + 1) % m)
        if len(p) > 2 and len(q) > 2: out.append((p[0], p[1])); continue
        if len(p) > 2: tp = ((q[0] - p[0])*1.5 - tq[0]/2, (q[1] - p[1])*1.5 - tq[1]/2)
        if len(q) > 2: tq = ((q[0] - p[0])*1.5 - tp[0]/2, (q[1] - p[1])*1.5 - tp[1]/2)
        for k in range(n):
            t = k/n; a, b, c, d = 2*t**3 - 3*t*t + 1, t**3 - 2*t*t + t, -2*t**3 + 3*t*t, t**3 - t*t
            out.append((a*p[0] + b*tp[0] + c*q[0] + d*tq[0], a*p[1] + b*tp[1] + c*q[1] + d*tq[1]))
    return out


def scaled(pts, k, cy=0, kx=None): return [(x*(kx or k), (y - cy)*k + cy) for x, y in pts]


def spread(o, mat):
    o.data.materials.clear(); o.data.materials.append(mat); return o


def turned(profile, mat, y=0, n=64, smooth=True, z=0, x=0):
    """A lathe piece whose axis points at the viewer."""
    o = lathe([(r, h) for r, h in profile], (0, 0), mat, n)
    for v in o.data.vertices: a, b, c = v.co; v.co = (a + x, -c + y, b + z)
    o.data.flip_normals(); o.data.update()
    for f in o.data.polygons: f.use_smooth = smooth
    return o


def ball(x, y, z, r, mat): 
    o = lathe([(r*sin(pi*i/14) if 0 < i < 14 else 1e-4, z - r*cos(pi*i/14)) for i in range(15)], (x, y), mat, 24)
    for f in o.data.polygons: f.use_smooth = True
    return o


def both(*parts):
    """The parts, and each once more on the back."""
    out = []
    for o in parts:
        back = link(o.copy()); back.data = o.data.copy(); back.data.transform(Matrix.Scale(-1, 4, (0, 1, 0))); back.data.flip_normals(); out += [o, back]
    return out


def shield():
    half = [(0, 1.16, 1), (.16, .92), (.52, .86), (.94, 1.02, 1), (.83, .55), (.86, .08), (.62, -.55), (0, -1.28, 1)]
    o = bezier(half + [(-p[0], *p[1:]) for p in reversed(half[1:-1])], 10)
    hole = lambda k: [(x*k, y*k + .1) for x, y in [(-.075, -.05), (-.17, -.42), (.17, -.42), (.075, -.05)] + [(.17*cos(a), .1 + .17*sin(a)) for a in [(-62 + 304*i/24)*pi/180 for i in range(25)]]]
    out = [slab(o, [scaled(o, .8, -.02)], .3, .06, CHROME(), front()), slab(scaled(o, .83, -.02), [hole(1.32)], .16, .03, DARK(), front())]
    inner = bezier([(-.5, .56, 1), (0, .5), (.5, .56, 1), (.45, -.02), (0, -.74, 1), (-.45, -.02)], 10); out.append(slab(inner, [hole(1.0)], .32, .055, CHROME(), front()))
    out += both(tube([(x, -.17, y) for x, y in hole(1.14)], .03, CHROME(), 3, True))
    out.append(slab(scaled(o, .4, .05), [], .03, .006, DARK(), front()))     # closes the keyhole half way, seen from either side
    for x, z in ((0, .83), (.71, .8), (-.71, .8), (.67, .1), (-.67, .1), (.4, -.68), (-.4, -.68)): out += both(ball(x, -.09, z, .05, CHROME()))
    return out, []


def disk():
    out = []
    for i in range(3):
        y = -.2 + i*.2
        out.append(turned([(.3, -.022), (.985, -.022), (1.0, -.012), (1.0, .012), (.985, .022), (.3, .022)], SPIN(), y, 96, False))
        if i < 2: out.append(turned([(.33, -.08), (.33, .08)], DARK(), y + .1, 48))
    out.append(turned([(.0001, .1), (.09, .1), (.11, .07), (.2, .07), (.24, .05), (.33, .05), (.35, .03), (.35, 0)], SPIN(), -.2, 64, False)); out += both(out.pop())
    for i in range(6): a = i*pi/3; out += both(turned([(.0001, .035), (.03, .035), (.04, .02), (.04, 0)], DARK(), -.27, 16, False, .2*sin(a)*1.35*.8, .2*cos(a)*1.35*.8))
    # arm: from a pivot at the lower right to the middle of the plates
    px, pz = 1.02, -.86; tip = (.42, .2); d = Vector((tip[0] - px, tip[1] - pz)); l = d.length; d.normalize(); n = Vector((-d.y, d.x))
    at = lambda t, s: (px + d.x*t*l + n.x*s, pz + d.y*t*l + n.y*s)
    arm = [at(-.2, .15), at(0, .2), at(.3, .13), at(.72, .055), at(1.0, .03), at(1.03, 0), at(1.0, -.03), at(.72, -.055), at(.3, -.13), at(0, -.2), at(-.2, -.15)]
    hole = lambda a, b, w: [at(a, w*.95), at(b, w*.45), at(b, -w*.45), at(a, -w*.95)]
    for i in range(4): out.append(slab(arm, [hole(.24, .62, .075)], .05, .012, CHROME(), front(-.3 + i*.2)))
    out.append(turned([(.0001, .42), (.1, .42), (.13, .39), (.17, .39), (.19, .36), (.19, -.36), (.17, -.39), (.13, -.39), (.1, -.42), (.0001, -.42)], CHROME(), 0, 40, False, pz, px))
    out += both(slab([at(.97, .055), at(1.07, .05), at(1.07, -.05), at(.97, -.055)], [], .03, .006, DARK(), front(-.265)))
    for o in out: o.data.transform(Matrix.Rotation(math.radians(-24), 4, 'Z') @ Matrix.Rotation(math.radians(14), 4, 'X'))
    return out, []


def arrows():
    """Two blades chasing each other: the update sign, drawn with a broad pen."""
    def blade(turn):
        a0, a1, r = 8, 146, .86; pts = []; w = lambda t: .035 + .19*math.sin(min(t*1.15, 1)*pi/2)**1.4
        seg = [(a0 + (a1 - a0)*i/22, i/22) for i in range(23)]
        P = lambda a, q: (q*cos((a + turn)*pi/180), q*sin((a + turn)*pi/180))
        outer = [P(a, r + w(t)*.9) for a, t in seg]; inner = [P(a, r - w(t)*.75) for a, t in seg]
        tail = P(a0 - 16, r + .1); head = [P(a1 + 1, r + .43), P(a1 + 5, r + .30), P(a1 + 33, r - .06), P(a1 + 3, r - .37), P(a1 + 1, r - .3)]
        return [tail, *outer, *head, *reversed(inner)]
    out = []
    for t in (0, 180):
        out.append(slab(blade(t), [], .34, .085, CHROME(), front()))
    core = [(.42*cos(a)*(1 if i % 2 else .36), .42*sin(a)*(1 if i % 2 else .36)) for i, a in enumerate([k*pi/4 + pi/4 for k in range(8)])]
    core = [(x*(1.25 if abs(x) < .01 else 1), y*(1.25 if abs(x) < .01 else 1)) for x, y in core]
    out.append(slab(core, [], .24, .05, CHROME(), front()))
    return out, []


def fan():
    out = [turned([(1.06, -.26), (1.19, -.26), (1.24, -.2), (1.24, .2), (1.19, .26), (1.06, .26), (1.1, .1), (1.1, -.1), (1.06, -.26)], CHROME(), 0, 96, False)]
    for i in range(4):
        a = pi/4 + i*pi/2; c, s = cos(a), sin(a); P = lambda u, v: (u*c - v*s, u*s + v*c)
        out.append(slab([P(1.17, .34), P(1.3, .16), P(1.56, 0), P(1.3, -.16), P(1.17, -.34)], [[P(1.33 + .055*cos(t), .055*sin(t)) for t in [k*pi/8 for k in range(16)]]], .3, .05, CHROME(), front()))
    for i in range(3):
        a = pi/2 + i*2*pi/3; out.append(tube([(.2*cos(a), .2, .2*sin(a)), (.65*cos(a + .12), .22, .65*sin(a + .12)), (1.12*cos(a + .3), .18, 1.12*sin(a + .3))], .035, DARK(), 2))
    blades = 9; vs, fs = [], []; nu, nv = 12, 8
    for b in range(blades):
        base = len(vs)
        for i in range(nu + 1):
            q = i/nu; r = .22 + .81*q; sweep = -.55*q**1.6; chord = .30 + .34*q - .12*q**3; pitch = math.radians(52 - 26*q)
            for j in range(nv + 1):
                t = j/nv - .5; bend = .10*(1 - 4*t*t)*chord; a = 2*pi*b/blades + sweep + (t*chord*cos(pitch) + bend*sin(pitch))/r*1.0
                vs.append((r*cos(a), t*chord*sin(pitch)*.9 - bend*cos(pitch), r*sin(a)))
        for i in range(nu): fs += [(base + i*(nv + 1) + j, base + i*(nv + 1) + j + 1, base + (i + 1)*(nv + 1) + j + 1, base + (i + 1)*(nv + 1) + j) for j in range(nv)]
    me = bpy.data.meshes.new('blades'); me.from_pydata(vs, [], fs); me.materials.append(SPIN()); o = link(bpy.data.objects.new('blades', me)); m = o.modifiers.new('s', 'SOLIDIFY'); m.thickness = .028; m.offset = 0
    o = to_mesh(o)
    for f in o.data.polygons: f.use_smooth = True
    o.data.set_sharp_from_angle(angle=math.radians(40)); out.append(o)
    out.append(turned([(.0001, .36), (.03, .33), (.1, .24), (.2, .19), (.29, .17), (.31, .13), (.31, -.16), (.0001, -.16)], SPIN(), 0, 48, True)); out[-1].data.set_sharp_from_angle(angle=math.radians(35))
    # the motor behind, held by the three struts: it stands still
    out.append(turned([(.34, -.15), (.34, -.23), (.31, -.27), (.24, -.28), (.22, -.25), (.13, -.25), (.11, -.28), (.05, -.32), (.0001, -.33)], CHROME(), 0, 48, False))
    for i in range(6): a = i*pi/3; out.append(ball(.175*cos(a), .255, .175*sin(a), .026, DARK()))
    return out, []


def rose():
    holes, panes = [ring(0, 0, .17)], []
    for i in range(7):
        a = pi/2 + i*2*pi/7; p = petal(0, 0, a, .31, .93, .235, 9); holes.append(p); panes.append((p, i))
        b = a + pi/7; c = ring(.98*cos(b), .98*sin(b), .125, 20); holes.append(c); panes.append((c, i + .5))
    panes.append((ring(0, 0, .17), 7))
    out = [slab(ring(0, 0, 1.2, 84), holes, .2, .045, CHROME(), front())]
    out.append(tube([(u, 0, v) for u, v in ring(0, 0, 1.2, 72)], .075, CHROME(), 3, True))
    for r, y in ((1.12, -.11), (.235, -.1)): out += both(tube([(u, y, v) for u, v in ring(0, 0, r, 72)], .03, CHROME(), 3, True))
    for i in range(7):
        a = pi/2 + (i + .5)*2*pi/7; c, s = cos(a), sin(a); P = lambda u, v: (u*c - v*s, u*s + v*c)
        out.append(slab([P(1.22, .13), P(1.32, .05), P(1.5, 0), P(1.32, -.05), P(1.22, -.13)], [], .16, .04, CHROME(), front()))
    glass = []
    for p, i in panes: o = sheet([(x, 0, y) for x, y in p], GLASS()); o['pane'] = i; glass.append(o)
    return out, glass


def hourglass():
    oct_ = lambda r: [(r*cos(pi/8 + i*pi/4), r*sin(pi/8 + i*pi/4)) for i in range(8)]
    out = []
    for s in (1, -1):
        prof = [(.0001, 1.2), (.6, 1.2), (.66, 1.16), (.66, 1.08), (.76, 1.04), (.78, 1.0), (.78, .94), (.72, .9), (.42, .88), (.38, .84), (.36, .8)]
        o = lathe([(r, z*s) for r, z in prof], (0, 0), CHROME(), 8, pi/8)
        if s < 0: o.data.flip_normals()
        out += [o, lathe([(1e-4, s*1.42), (.05, s*1.3), (.14, s*1.24), (.16, s*1.2)] if s < 0 else [(.16, 1.2), (.14, 1.24), (.05, 1.3), (1e-4, 1.42)], (0, 0), CHROME(), 8, pi/8)]
    for i in range(4):
        a = pi/4 + i*pi/2
        for k in range(3): out.append(tube([(.62*cos(a) + .035*cos(t*9 + k*2*pi/3), .62*sin(a) + .035*sin(t*9 + k*2*pi/3), -.92 + 1.84*t) for t in [j/30 for j in range(31)]], .034, CHROME(), 1))
        for z in (0, .7, -.7): out.append(ball(.62*cos(a), .62*sin(a), z, .085, CHROME()))
    bulb = lambda z: .055 + .40*math.sin(min(abs(z)/.86, 1)**.8*pi*.62)**1.25
    zs = [-.86 + 1.72*i/40 for i in range(41)]
    g = lathe([(bulb(z), z) for z in zs], (0, 0), GLASS(), 32); g['pane'] = 9
    top = [(1e-4, .30), (bulb(.33)*.8, .30), (bulb(.31)*.94, .32)]; out.append(lathe([(1e-4, .02)] + [(bulb(z)*.93, z) for z in [i*.31/10 for i in range(1, 11)]] + [(bulb(.31)*.86, .335), (.2, .325), (1e-4, .32)], (0, 0), CHROME(), 32))
    out.append(lathe([(1e-4, -.84), (bulb(-.8)*.93, -.84), (bulb(-.7)*.93, -.7), (bulb(-.62)*.93, -.62), (.3, -.53), (.14, -.45), (.05, -.38), (.012, -.3), (.010, .03)], (0, 0), CHROME(), 32))
    for f in [f for o in out[-2:] + [g] for f in o.data.polygons]: f.use_smooth = True
    return out, [g]


RELICS = dict(shield=shield, disk=disk, arrows=arrows, fan=fan, rose=rose, hourglass=hourglass)


def make(name):
    solid, glass = RELICS[name]()
    for o in [*solid, *glass]:
        while o.data.uv_layers: o.data.uv_layers.remove(o.data.uv_layers[0])
        uv = o.data.uv_layers.new(name='light'); u = o.get('pane', 0)/16
        for l in uv.data: l.uv = (u, 0)
    o = join([*solid, *glass], name); o.data.shade_smooth(); o.data.set_sharp_from_angle(angle=math.radians(32)); o.data.update(); return o


if __name__ == '__main__':
    out, what = sys.argv[-2:]; clear(); s = gpu(64)
    if what == 'look':
        for i, n in enumerate(RELICS): o = make(n); o.location = ((i % 3)*3.4, 0, -(i//3)*3.3); o.rotation_euler.z = math.radians(-22)
        t = s.world.node_tree; e = t.nodes.new('ShaderNodeTexEnvironment'); e.image = bpy.data.images.load(out + '/env.exr'); b = t.nodes['Background']; b.inputs[1].default_value = 1; t.links.new(e.outputs[0], b.inputs[0])
        c = bpy.data.cameras.new('c'); o = link(bpy.data.objects.new('c', c)); o.location = (3.4, -14, -1.65); o.rotation_euler = (pi/2, 0, 0); c.lens = 46; s.camera = o; s.render.film_transparent = True
        s.view_settings.view_transform = 'Standard'; s.render.resolution_x, s.render.resolution_y = 1500, 1000; s.render.filepath = out + '/relics.png'; bpy.ops.render.render(write_still=True)
    elif what == 'stills':                               # for visitors without a graphics card, and for calm mode
        t = s.world.node_tree; e = t.nodes.new('ShaderNodeTexEnvironment'); e.image = bpy.data.images.load(out + '/env.exr'); b = t.nodes['Background']; b.inputs[1].default_value = .8; t.links.new(e.outputs[0], b.inputs[0])
        c = bpy.data.cameras.new('c'); o = link(bpy.data.objects.new('c', c)); o.location = (0, -9, .4); o.rotation_euler = (pi/2 - .044, 0, 0); c.lens = 96; s.camera = o; s.render.film_transparent = True; s.cycles.samples = 256
        for at, size, power in (((-5, -5, 3), (2.2, 7), 260), ((6, -3, 2), (1.2, 7), 150), ((0, -3, 6), (6, 2), 90)):
            l = bpy.data.lights.new('l', 'AREA'); l.shape = 'RECTANGLE'; l.size, l.size_y = size; l.energy = power; p = link(bpy.data.objects.new('l', l)); p.location = at; p.rotation_euler = (-Vector(at)).to_track_quat('-Z', 'Y').to_euler()
        s.view_settings.view_transform = 'AgX'; s.view_settings.look = 'AgX - Punchy'; s.view_settings.exposure = -.35; s.render.resolution_x = s.render.resolution_y = 900
        for n in RELICS:
            o = make(n); o.rotation_euler.z = math.radians(-20 if n in ('disk', 'fan', 'hourglass') else 20)
            if n == 'rose':
                uv = o.data.uv_layers['light'].data; g = o.data.materials.find('glass')
                for i, c in enumerate(((.95, .97, 1), (.06, .73, .51), (.94, .27, .27), (.23, .51, .96), (.96, .62, .04), (.55, .36, .96), (.22, .74, .97), (.95, .97, 1))):
                    m = principled(tuple(x*x for x in c), .12, 0); m = m if isinstance(m, bpy.types.Material) else material(f'pane{i}', m); o.data.materials.append(m); at = len(o.data.materials) - 1
                    for f in o.data.polygons:
                        if f.material_index == g and int(uv[f.loop_start].uv.x*16 + .01) == i: f.material_index = at
            s.render.filepath = f'{out}/still-{n}.png'; bpy.ops.render.render(write_still=True); bpy.data.objects.remove(o)
    else:
        from bake import export
        for n in RELICS:
            o = make(n); at = o.data.color_attributes.new('shade', 'FLOAT_COLOR', 'CORNER'); o.data.color_attributes.active_color = at
            s.world.light_settings.distance = 1.2; s.cycles.samples = 128; s.render.bake.target = 'VERTEX_COLORS'
            bpy.ops.object.select_all(action='DESELECT'); o.select_set(True); bpy.context.view_layer.objects.active = o
            bpy.ops.object.bake(type='AO'); export(o, f'{out}/{n}.bin'); bpy.data.objects.remove(o)
