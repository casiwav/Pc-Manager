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
a = np.load(src/'env.npy'); a = a/(1 + a); save(np.sqrt(np.clip(a, 0, 1)), 'env.webp', 82)

import gzip, json, struct
for name, parts in (('nave', ('bay', 'end')), ('relics', ('shield', 'disk', 'arrows', 'fan', 'rose', 'hourglass'))):
    data = [(p, (src/f'{p}.bin').read_bytes()) for p in parts]; data = [(p, b + b'\0'*(-len(b) % 4)) for p, b in data]
    head = json.dumps([[p, len(b)] for p, b in data], separators=(',', ':')).encode(); head += b' '*(-len(head) % 4)
    raw = struct.pack('<I', len(head)) + head + b''.join(b for _, b in data); (out/f'{name}.bin').write_bytes(gzip.compress(raw, 9, mtime=0)); print(name, len(raw)//1024, '->', (out/f'{name}.bin').stat().st_size//1024, 'KB')
