"""Measure panel disparity in synchronized native submission dumps from the test HMD."""
from pathlib import Path
import argparse
import json

import numpy as np
from PIL import Image

if __package__:
    from .bitmap_storage import bitmap_root
else:
    from bitmap_storage import bitmap_root


def measure(left, right, rect, search):
    """Find the strongest normalized correlation in either horizontal direction."""
    x, y, w, h = rect
    if left.shape != right.shape or left.ndim != 2 or min(w, h) < 8 or search < 3:
        raise ValueError("Expected matching grayscale eyes and a textured patch")
    if x < search or x+w+search > left.shape[1] or y < 3 or y+h+3 > left.shape[0]:
        raise ValueError("Patch search extends outside the eye")

    # Suppress low-frequency shading. A blank area cannot establish disparity.
    def edges(a):
        a = a.astype(np.float32)
        return 2*a[1:, 1:] - a[:-1, 1:] - a[1:, :-1]

    ref = edges(left[y:y+h, x:x+w])
    norm = np.sqrt(np.sum(ref*ref))
    if norm < 4*np.sqrt(ref.size):
        raise ValueError("Insufficient texture")
    scores = []
    for dy in range(-3, 4):
        for dx in range(-search, search+1):
            other = edges(right[y+dy:y+h+dy, x-dx:x+w-dx])
            score = np.sum(ref*other) / (norm*np.sqrt(np.sum(other*other)) + 1e-9)
            scores.append((float(score), dx, dy))
    peak, dx, dy = max(scores)
    alternate = max(s for s, i, j in scores if abs(i-dx) > 1 or abs(j-dy) > 1)
    return dict(disparity=dx, vertical=dy, correlation=peak, margin=peak-alternate)


def eyes(folder, frame):
    for side in ('left','right'):
        with Image.open(bitmap_root(folder) / f'compositor-{side}-{frame}.bmp-submitted.bmp') as image:
            yield np.asarray(image.convert('L'))[::-1]

def verify(folder, frame, rect):
    """Evaluate a manually identified panel region on the symmetric test HMD."""
    def read(name):
        return json.loads((folder/f'{name}-{frame}.json').read_bytes())

    capture = read('capture')
    details = read('capture-diagnostics')
    ui = details['overlayCapture']
    if (capture['frame'] != frame or capture['gameFrame'] != details['gameFrame']
            or details['applicationFocused'] is not True or not ui['depthSlice']
            or not ui['selectedCount'] or ui['restorationConflicts'] or ui['unexpectedGeometryChanges']):
        raise ValueError('Missing focused, consistent depth-slice evidence')
    projections = details['projectionRaw']
    if len(projections) != 2 or any(
            [eye[key] for key in ('left', 'right', 'top', 'bottom')] != [-1, 1, -1, 1]
            for eye in projections):
        raise ValueError('Requires symmetric 90-degree test projections')
    scale = capture['unitsPerMeter']
    depth = ui['planeDistance']
    baseline = np.subtract(capture['eye1Position'], capture['eye0Position'])
    # World-space Transform positions are floats. Allow each eye the same
    # coordinate-dependent rounding budget as verify_captures.py.
    extent = np.max(np.abs([capture['eye0Position'], capture['eye1Position']]))
    tolerance = 2 * max(2e-5, extent * 2e-7)
    x, y, z, w = capture['eye0Rotation']
    right_axis = np.array([1 - 2*(y*y + z*z), 2*(x*y + z*w), 2*(x*z - y*w)])
    if not (scale > 0 and np.isfinite(depth) and depth > 0
            and tolerance < .002 * scale and np.linalg.norm(baseline - .064*scale*right_axis) <= tolerance
            and np.allclose(capture['eye0Rotation'], capture['eye1Rotation'], atol=1e-5)):
        raise ValueError('Requires the 64 mm parallel simulated eye pair')
    left, right = eyes(folder, frame)
    if left.shape != (capture['eyeHeight'], capture['eyeWidth']):
        raise ValueError('Incorrect submission dimensions')
    expected = .5 * capture['eyeWidth'] * .064 * scale / depth
    if not 3 <= expected <= 100:
        raise ValueError('Expected offset outside supported range')
    result = measure(left, right, rect, int(np.ceil(expected*2)))
    result.update(frame=frame, expected_px=expected, region=rect)
    if (result['correlation'] < .8 or result['margin'] < .15 or result['vertical'] != 0
            or abs(result['disparity'] - expected) > 1):
        raise ValueError(f'Panel match ambiguous or inconsistent with configured depth: {result}')
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description='Check submitted stereo offset in a known panel region. Assumes the symmetric test HMD.')
    parser.add_argument('folder', type=Path)
    parser.add_argument('frames', type=int, nargs='+')
    parser.add_argument('--region', type=int, nargs=4, metavar=('X','Y','W','H'), required=True,
                        help='Left eye pixels from top left. Select a textured panel region away from edges.')
    args = parser.parse_args()
    print(json.dumps([verify(args.folder, frame, args.region) for frame in args.frames], indent=2))
