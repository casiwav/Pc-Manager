"""python pack.py <bake folder>: turns the baked light and the reflection map into the grey pictures the page loads."""
import sys, os
os.environ['OPENCV_IO_ENABLE_OPENEXR'] = '1'
import numpy as np
from pathlib import Path
from PIL import Image
src = Path(sys.argv[1]); out = Path(__file__).resolve().parents[1]/'src/assets/church'; out.mkdir(exist_ok=True)


def save(a, name, q): Image.fromarray(np.uint8(np.clip(a, 0, 1)*255 + .5)).save(out/name, quality=q, method=6); print(name, (out/name).stat().st_size//1024, 'KB')


for what, size in (('bay', 2048), ('end', 1024)):
    parts = []
    for g in ('right', 'left', 'end'):
        a = np.load(src/f'{what}-{g}.npy').astype('f'); i = Image.fromarray(a)
        a = np.asarray(i.resize((size, size), Image.LANCZOS) if size != a.shape[0] else i); print(what, g, 'p50', np.percentile(a, 50), 'p99.5', np.percentile(a, 99.5)); parts.append(np.clip(a, 0, None))
    save(np.sqrt(np.clip(np.concatenate(parts, 0)/LIMIT if (LIMIT := 4.) else 0, 0, 1)), f'{what}.webp', 62)
a = np.load(src/'env.npy')
# The windows of the reflection map were rendered as plain light, so a flat mirror showed a white box. This puts the lead and the
# panes of the drawn windows (GLASS in church.js) on them. The map was taken from (0, 27.2, 2.3); the floor mirrors what is below.
h, w = a.shape; K = 4; v, u = ((np.arange(h*K) + .5)/(h*K))[:, None], ((np.arange(w*K) + .5)/(w*K))[None]
az, up = (u - .5)*2*np.pi, (.5 - v)*np.pi; dx, dy, dz = np.sin(az)*np.cos(up), np.cos(az)*np.cos(up), np.sin(up)*np.ones_like(u); pane = np.ones((h*K, w*K), 'f')
def leaded(x, y):
    p = np.stack([x + y, x - y]); c = np.floor(p); e = np.abs(p - c - .5).max(0); s = np.sin(c[0]*127.1 + c[1]*311.7)*43758.5453
    return np.where(e < .42, .35 + .75*(s - np.floor(s)), .02)          # the lead is a little wider than in the drawing: one dot of the map is 3 cm there
for at, lo, hi in ((8.72, 1.7, 8.1), (4.86, 10.5, 15.2)):
    t = at/np.maximum(np.abs(dx), 1e-4); z = np.abs(2.3 + dz*t); y = 27.2 + dy*t; on = (z > lo) & (z < hi) & (np.abs(y - 27.2) < 40); pane[on] = leaded(z*2.6, y*1.7)[on]
pane = pane.reshape(h, K, w, K).mean((1, 3)); lit = np.clip((a - 4)/3, 0, 1); a = a*(1 + lit*(pane - 1))
a = a/(1 + a); save(np.sqrt(np.clip(a, 0, 1)), 'env.webp', 82)

import gzip, json, struct
for name, parts in (('nave', ('bay', 'end')), ('relics', ('shield', 'disk', 'arrows', 'fan', 'rose', 'hourglass'))):
    data = [(p, (src/f'{p}.bin').read_bytes()) for p in parts]; data = [(p, b + b'\0'*(-len(b) % 4)) for p, b in data]
    head = json.dumps([[p, len(b)] for p, b in data], separators=(',', ':')).encode(); head += b' '*(-len(head) % 4)
    raw = struct.pack('<I', len(head)) + head + b''.join(b for _, b in data); (out/f'{name}.bin').write_bytes(gzip.compress(raw, 9, mtime=0)); print(name, len(raw)//1024, '->', (out/f'{name}.bin').stat().st_size//1024, 'KB')
