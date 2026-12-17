"""Compare depth-slice UI placement against the actual scene view in tilt-retaining captures."""
import argparse
import json
from pathlib import Path

import numpy as np

if __package__:
    from .measure_simulated_eyes import completed_captures, fixture_rotation, require, rotation, view_center
else:
    from measure_simulated_eyes import completed_captures, fixture_rotation, require, rotation, view_center


def check_oblique(projection, scene, relative, depth):
    """Intersect corner rays with the head plane independently of the clip coefficients."""
    p = np.asarray(projection, dtype=float)
    require(p.shape == (4, 4) and np.isfinite(p).all(), "Invalid slice projection")
    np.testing.assert_allclose(p[[0, 1, 3]], np.asarray(scene)[[0, 1, 3]], rtol=0, atol=2e-5)
    for x in (-1, 1):
        for y in (-1, 1):
            ray = np.array([(x + p[0, 2]) / p[0, 0], (y + p[1, 2]) / p[1, 1], 1])
            forward = (relative @ ray)[2]
            require(forward > 0, "UI corner behind eye")
            position = np.diag([1, 1, -1]) @ ray * (depth / forward)
            for scale in (1, .989, 1.011):
                clip = p @ np.append(position * scale, 1)
                z = clip[2] / clip[3]
                if scale == 1:
                    require(abs(z) < .001, "UI plane clipped or off center")
                else:
                    require(z < -1 if scale < 1 else z > 1, "UI depth window widened")


def errors(data, overlay, projections=None):
    require(data["retainGameTilt"] and overlay["depthSlice"] and data["sliceViewReads"] == [1, 1],
            "Expected one depth-slice render per eye with game tilt retained")
    scale = data["unitsPerMeter"]
    base = rotation(data["baseRotation"])
    reference = base @ rotation(data["originRotation"]).T
    basis = reference @ rotation(data["headRotation"])
    anchor = data["basePosition"] + base @ (np.array(data["cameraOffsetMm"]) * scale / 1000)
    head = anchor + reference @ (np.subtract(data["headPosition"], data["originPosition"]) * scale)
    distance = float(np.float32(overlay["planeDistance"]))
    require(scale > 0 and distance > 0, "Invalid world scale or panel distance")
    for i in range(2):
        relative = fixture_rotation(i, projections is not None)
        eye_basis = basis @ relative
        center = view_center(data, i, eye_basis)
        if projections is not None:
            check_oblique(data["sliceProjections"][i], projections[i]["beforeRenderCallback"],
                          relative, distance / 8)
        target = head - 4 * distance * basis[:, 2] + (center - head) / 8
        matrices = np.asarray([data[key][i] for key in ("sliceBefore", "sliceViews")],
                              dtype=np.float32).astype(np.float64)
        require(matrices.shape == (2, 4, 4) and np.isfinite(matrices).all() and
                np.array_equal(matrices[0, :, :3], matrices[1, :, :3]) and
                (matrices[:, 3] == [0, 0, 0, 1]).all(), "Unexpected UI view change")
        np.testing.assert_allclose(matrices[0, :3, :3], np.diag([1, 1, -1]) @ eye_basis.T, atol=2e-5, rtol=0)
        # Camera-space translation residual in micrometers of the scaled UI scene.
        yield np.linalg.norm(matrices[:, :3, :3] @ target + matrices[:, :3, 3], axis=1) * 1e6 / scale


def audit_slice(folder, canted=False):
    images = folder / "UnityVR-evidence"
    results = []
    for path in completed_captures(images):
        data = json.loads(path.read_bytes())
        details = json.loads((images / f"capture-diagnostics-{data['frame']}.json").read_bytes())
        results.extend(errors(data, details["overlayCapture"], details["projectionRaw"] if canted else None))
    before, after = np.array(results).T
    require(np.isfinite(results).all(), "Nonfinite UI error")
    return dict(eyes=len(results), median_um=np.median(results, axis=0).tolist(),
                max_um=np.max(results, axis=0).tolist(), improved=int(sum(after < before)),
                regressed=int(sum(after > before)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--canted", action="store_true", help="Check outward eye rotations and oblique clipping")
    args = parser.parse_args()
    report = audit_slice(args.folder, args.canted)
    print(json.dumps(report, indent=2))
    require(not report["regressed"], "UI alignment regressed")
