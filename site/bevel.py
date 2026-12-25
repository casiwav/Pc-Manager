"""Makes the bevel map of a metal picture: which way its surface leans, taken from the distance to its outline.
Its alpha is the solid shape, because the dark parts of the picture itself are see-through.

    python site/bevel.py wordmark      # needs numpy, scipy and Pillow; writes src/assets/wordmark-bevel.webp
"""
import pathlib, sys
import numpy as np
from PIL import Image
from scipy import ndimage as nd

assets = pathlib.Path(__file__).parent / "src/assets"
for name in sys.argv[1:]:
    alpha = np.asarray(Image.open(assets / f"{name}.webp").convert("RGBA"))[..., 3] / 255
    solid = nd.binary_closing(np.pad(alpha > .07, 12), iterations=5)[12:-12, 12:-12]
    solid = nd.binary_opening(solid, iterations=1)
    depth = nd.gaussian_filter(nd.distance_transform_edt(solid), max(alpha.shape) / 480)
    y, x = np.gradient(depth)
    n = np.dstack([-x, y, np.full_like(x, .75)])        # y up; the ridge in the middle of a stroke faces the viewer
    n = nd.gaussian_filter(n / np.linalg.norm(n, axis=2, keepdims=True), (1.6, 1.6, 0))
    n = np.dstack([np.clip(n * .5 + .5, 0, 1), nd.gaussian_filter(solid.astype(float), .8)])
    Image.fromarray(np.uint8(n * 255)).save(assets / f"{name}-bevel.webp", quality=88, method=6, exact=True)
