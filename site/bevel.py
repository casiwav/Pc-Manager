"""Makes the bevel map of a metal picture: which way its surface leans, taken from the distance to its outline.
The picture itself has to be cut out cleanly: opaque inside the letters, nothing outside.

    python site/bevel.py wordmark      # needs numpy, scipy and Pillow; writes src/assets/wordmark-bevel.webp
"""
import pathlib, sys
import numpy as np
from PIL import Image
from scipy import ndimage as nd

assets = pathlib.Path(__file__).parent / "src/assets"
for name in sys.argv[1:]:
    alpha = np.asarray(Image.open(assets / f"{name}.webp").convert("RGBA"))[..., 3] / 255
    depth = nd.gaussian_filter(nd.distance_transform_edt(alpha > .5), max(alpha.shape) / 480)
    y, x = np.gradient(depth)
    n = np.dstack([-x, y, np.full_like(x, .75)])        # y up; the ridge in the middle of a stroke faces the viewer
    n = nd.gaussian_filter(n / np.linalg.norm(n, axis=2, keepdims=True), (1.6, 1.6, 0))
    Image.fromarray(np.uint8(np.clip(n * .5 + .5, 0, 1) * 255)).save(assets / f"{name}-bevel.webp", quality=88, method=6)
