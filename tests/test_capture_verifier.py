"""Exercise the verifier CLI with independent recorded geometry, without a runtime."""
import json
import math
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]


def compose(a, b):
    v, w = np.array(a[:3]), np.array(b[:3])
    return [*(a[3]*w + b[3]*v + np.cross(v, w)), a[3]*b[3] - v@w]


def apply_motion(name, runtime, captured, version):
    translation = {'x': [.25, 0, 0], 'y': [0, .2, 0], 'z': [0, 0, .25]}.get(name, [0, 0, 0])
    axis, degrees = {'yaw': (1, 30), 'pitch': (0, 20), 'roll': (2, 15)}.get(name, (0, 0))
    angle = math.radians(degrees)
    unit = np.eye(3)[axis]
    # Rodrigues rotation in the runtime's right-handed coordinates.
    cross = np.cross(unit, np.eye(3)).T
    matrix = np.eye(3) + math.sin(angle)*cross + (1-math.cos(angle))*cross@cross
    runtime['transform'] = np.column_stack((matrix, np.array(translation)+[0, 1.7, 0])).ravel().tolist()
    delta = np.array(translation)*[1, 1, -1]
    head = [*(unit*math.sin(angle/2)*[-1, -1, 1]), math.cos(angle/2)]
    captured.update(headPosition=(delta+[0, 1.7, 0]).tolist(), headRotation=head)
    anchor = [0, -math.sqrt(.5), 0, math.sqrt(.5)] if version == 2 else [0, 0, 0, 1]
    for eye, offset in enumerate(runtime['eyeOffsetX']):
        point = delta + matrix[:, 0]*offset*[1, 1, -1]
        if version == 2:
            point = 2*np.array([-point[2], point[1], point[0]])
        captured[f'eye{eye}Position'] = point.tolist()
        cant = math.radians((10, -10)[eye])/2 if version == 2 else 0
        captured[f'eye{eye}Rotation'] = compose(compose(anchor, head), [0, math.sin(cant), 0, math.cos(cant)])


class CaptureVerifierChecks(unittest.TestCase):
    def test_large_altitude_cannot_mask_a_lateral_placement_error(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            run = self.fixture(directory, 2)
            path = run / 'reset/capture-1.json'
            record = json.loads(path.read_text())
            for key in ('basePosition', 'eye0Position', 'eye1Position'):
                record[key][1] += 502
            path.write_text(json.dumps(record))
            result = self.verify(run, directory)
            self.assertEqual(result.returncode, 0, result.stderr)
            # Leave IPD unchanged. The old scalar bound at this height was ~100 micrometers.
            for key in ('eye0Position', 'eye1Position'):
                record[key][2] += .00005
            path.write_text(json.dumps(record))
            result = self.verify(run, directory)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn('per-axis position', result.stderr)

    def test_session_verification_uses_original_images_and_checks_each_probe(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            run = self.fixture(directory, 2)
            source = directory / "UnityVR-evidence"
            source.mkdir()
            (directory / "receipt.yaml").write_text(json.dumps(dict(
                process_id="42", state="active", rendering_active="true", run_id="test")))
            for frame, folder in enumerate(sorted(run.iterdir()), 1):
                probe = folder / "runtime.json"
                probe.write_text(json.dumps(dict(json.loads(probe.read_text()), focusProcess=42, lastRenderer=42)))
                capture = folder / "capture-1.json"
                capture.write_text(json.dumps(dict(json.loads(capture.read_text()), frame=frame)))
                (source / f"capture-{frame}.json").write_bytes(capture.read_bytes())
                for eye in (0, 1):
                    (folder / f"eye-{eye}-1.png").rename(source / f"eye-{eye}-{frame}.png")
            options = ("--session-dir", str(directory))
            result = self.verify(run, directory, *options)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(json.loads((directory / "report.json").read_text())["process_id"], 42)
            runtime = json.loads(probe.read_text())
            probe.write_text(json.dumps(dict(runtime, lastRenderer=41)))
            self.assertIn("wrong session renderer", self.verify(run, directory, *options).stderr)
            probe.write_text(json.dumps(runtime))
            capture.write_text(capture.read_text() + " ")
            self.assertIn("differs from original session", self.verify(run, directory, *options).stderr)

    def test_camera_local_offset_precedes_origin_yaw(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            run = self.fixture(directory, 2)
            for path in run.glob('*/capture-1.json'):
                record = json.loads(path.read_text())
                record['cameraOffsetMm'] = [100, -25, 50]
                for key in ('eye0Position', 'eye1Position'):
                    record[key] = (np.array(record[key]) + [.2, -.05, .1]).tolist()
                path.write_text(json.dumps(record))
            options = ('--camera-offset-mm', '100', '-25', '50')
            result = self.verify(run, directory, *options)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn('camera offset mismatch', self.verify(run, directory, *options[:-1], '0').stderr)

    def test_profile_is_checked_independently_of_consistent_eye_geometry(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            run = self.fixture(directory, 2)
            def check(scale, tilt):
                return self.verify(run, directory, '--tracking-profile', scale, tilt)
            self.assertEqual(check('2', 'false').returncode, 0)
            self.assertIn('tracking scale mismatch', check('1', 'false').stderr)
            self.assertIn('tracking tilt mismatch', check('2', 'true').stderr)
            self.assertEqual(check('nan', 'false').returncode, 2)
            self.assertEqual(check('2', 'off').returncode, 2)

    def fixture(self, directory, version):
        run = directory / 'run'
        for name in ('x', 'y', 'z', 'yaw', 'pitch', 'roll', 'reset'):
            folder = run / name
            folder.mkdir(parents=True)
            runtime = dict(valid=True, serial='unityvr-diagnostic-simulated-hmd-001', eyeOffsetX=[-.032, .032])
            captured = dict(frame=1, basePosition=[0, 0, 0], baseRotation=[0, 0, 0, 1],
                            gameCameraRestored=True)
            if version == 2:
                # World scale is two, origin yaw is 90 degrees.
                # Default removal of a 45-degree game pitch leaves a horizontal anchor.
                captured.update(evidenceVersion=2, vrFrameId=7, generation=2,
                                unitsPerMeter=2, retainGameTilt=False,
                                originPosition=[0, 1.7, 0],
                                originRotation=[0, math.sqrt(.5), 0, math.sqrt(.5)],
                                baseRotation=[math.sin(math.pi/8), 0, 0, math.cos(math.pi/8)])
                runtime['eyeToHead'] = []
                for eye, yaw in enumerate((10, -10)):
                    angle = math.radians(yaw)
                    # Raw OpenVR right-handed yaw is the inverse Unity yaw.
                    runtime['eyeToHead'].append([math.cos(angle), 0, -math.sin(angle),
                                                -.032 if eye == 0 else .032,
                                                0, 1, 0, 0, math.sin(angle), 0, math.cos(angle), 0])
            apply_motion(name, runtime, captured, version)
            (folder/'runtime.json').write_text(json.dumps(runtime))
            (folder/'capture-1.json').write_text(json.dumps(captured))
            for eye in (0, 1):
                Image.new('RGB', (8, 8), ('red', 'blue')[eye]).save(folder/f'eye-{eye}-1.png')
        return run

    def verify(self, run, directory, *options):
        return subprocess.run([sys.executable, str(ROOT/'diagnostics/verify_captures.py'),
                               str(run), '--output', str(directory/'report.json'), *options],
                              capture_output=True, text=True, timeout=20)

    def test_scaled_dimensions_and_second_eye_projection(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            matrix = [[1,0,0,0],[0,1,0,0],[0,0,-100.04/99.96,-8/99.96],[0,0,-1,0]]
            for folder in run.iterdir():
                probe = folder/'runtime.json'
                runtime = json.loads(probe.read_text())
                runtime.update(width=16, height=16, projectionRaw=[
                    dict(runtimeMatrixAtNear1Far2500=sum(matrix, [])) for _ in range(2)])
                probe.write_text(json.dumps(runtime))
                capture = folder/'capture-1.json'
                value = json.loads(capture.read_text())
                value.update(renderScale='0.5', eyeWidth=8, eyeHeight=8, gameFrame=12)
                capture.write_text(json.dumps(value))
                details = dict(gameFrame=12, selectedCamera='main', cameras=[dict(name='main',near=.3,far=100)], projectionRaw=[
                    dict(eye=eye, beforeRenderCallback=matrix) for eye in range(2)])
                (folder/'capture-diagnostics-1.json').write_text(json.dumps(details))
            options = ('--render-scale', '0.5')
            result = self.verify(run, directory, *options)
            self.assertEqual(result.returncode, 0, result.stderr)
            details_file = run/'reset/capture-diagnostics-1.json'
            details = json.loads(details_file.read_text())
            clip = (*options, '--check-near-planes', '.04', '.3')
            self.assertEqual(self.verify(run, directory, *clip).returncode, 0)
            self.assertIn('desktop near clip', self.verify(run, directory, *clip[:-1], '.4').stderr)
            details['projectionRaw'][1]['beforeRenderCallback'][2][3] = -.6
            details_file.write_text(json.dumps(details))
            self.assertIn('eye clip depth', self.verify(run, directory, *clip).stderr)
            details['projectionRaw'][1]['beforeRenderCallback'][0][2] = .1
            details_file.write_text(json.dumps(details))
            self.assertIn('eye projection', self.verify(run, directory, *options).stderr)
            for eye in (0, 1):
                Image.new('RGB', (9, 8)).save(run/f'reset/eye-{eye}-1.png')
            self.assertIn('eye dimensions', self.verify(run, directory, *options).stderr)

    def test_early_pose_ordering_accepts_delays_and_rejects_reused_frames(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            for i, case in enumerate(('x', 'y', 'z', 'yaw', 'pitch', 'roll', 'reset')):
                capture = run/case/'capture-1.json'
                value = json.loads(capture.read_text())
                value.update(earlyPose=True, gameFrame=10+5*i, vrFrameId=1+4*i,
                             poseRequestFrame=10+5*i-(i % 2))
                capture.write_text(json.dumps(value))
            result = self.verify(run, directory, '--check-early-pose')
            self.assertEqual(result.returncode, 0, result.stderr)
            report = json.loads((directory/'report.json').read_text())['results']
            self.assertEqual([r['pose_wait_unity_frames'] for r in report], [0,1,0,1,0,1,0])
            self.assertEqual(report[-1]['unity_frame_delta'], 5)
            self.assertEqual(report[-1]['vr_frame_delta'], 4)
            for edits, error in [({'vrFrameId': 21}, 'frame sequence'), ({'generation': 99}, 'frame sequence'),
                                 ({'poseRequestFrame': 35}, 'overlapping pose request'),
                                 ({'poseRequestFrame': 41}, 'invalid pose request')]:
                capture.write_text(json.dumps(dict(value, **edits)))
                self.assertIn(error, self.verify(run, directory, '--check-early-pose').stderr)

    def test_depth_slice_requires_no_scans_and_both_ui_passes(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            renders = [dict(eye=i, gameAttempted=True, gameReturned=True, uiAttempted=True, uiReturned=True)
                       for i in range(2)]
            timing = dict(scans=[], droppedScans=0, cameraRenders=renders)
            ui = dict(depthSlice=True, afterImageEffects=True, selectedCount=1, originalMask=3,
                      appliedMask=3, isolatedLayer=-1, isolatedObjectCount=0, restorationConflicts=0,
                      unexpectedGeometryChanges=0, wallTiming=timing)
            details = dict(gameFrame=12, overlayCapture=ui)
            for folder in run.iterdir():
                capture = folder/'capture-1.json'
                value = json.loads(capture.read_text())
                value['gameFrame'] = 12
                capture.write_text(json.dumps(value))
                (folder/'capture-diagnostics-1.json').write_text(json.dumps(details))
            result = self.verify(run, directory, '--check-depth-slice')
            self.assertEqual(result.returncode, 0, result.stderr)
            target = run/'yaw/capture-diagnostics-1.json'
            timing['droppedScans'] = 1
            target.write_text(json.dumps(details))
            self.assertIn('unexpected layer scans', self.verify(run, directory, '--check-depth-slice').stderr)
            timing['droppedScans'] = 0
            renders[1]['uiReturned'] = False
            target.write_text(json.dumps(details))
            self.assertIn('incomplete UI pass', self.verify(run, directory, '--check-depth-slice').stderr)

    def test_native_left_submission_matches_only_after_row_flip(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            for folder in run.iterdir():
                eye = Image.new('RGB', (8, 8), 'red')
                eye.putpixel((1, 0), (0, 255, 0))
                eye.save(folder/'eye-0-1.png')
                eye.transpose(Image.Transpose.FLIP_TOP_BOTTOM).save(folder/'compositor-left-1.bmp-submitted.bmp')
            result = self.verify(run, directory, '--check-left-submission')
            self.assertEqual(result.returncode, 0, result.stderr)
            eye.save(run/'roll/compositor-left-1.bmp-submitted.bmp')
            result = self.verify(run, directory, '--check-left-submission')
            self.assertIn('left submission mismatch', result.stderr)

    def test_stereo_requires_both_submissions_and_decodable_mirrors(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            for folder in run.iterdir():
                for index, side in enumerate(('left', 'right')):
                    with Image.open(folder/f'eye-{index}-1.png') as eye:
                        eye.save(folder/f'compositor-{side}-1.bmp')
                        eye.transpose(Image.Transpose.FLIP_TOP_BOTTOM).save(folder/f'compositor-{side}-1.bmp-submitted.bmp')
            result = self.verify(run, directory, '--check-stereo-submission')
            self.assertEqual(result.returncode, 0, result.stderr)
            (run/'roll/compositor-right-1.bmp').write_bytes(b'broken')
            self.assertNotEqual(self.verify(run, directory, '--check-stereo-submission').returncode, 0)
            target = run/'roll/compositor-right-1.bmp-submitted.bmp'
            target.write_bytes((run/'roll/compositor-left-1.bmp-submitted.bmp').read_bytes())
            self.assertIn('right submission mismatch', self.verify(run, directory, '--check-stereo-submission').stderr)

    def test_legacy_records_remain_valid(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            result = self.verify(self.fixture(directory, 1), directory)
            self.assertEqual(result.returncode, 0, result.stderr)
            report = json.loads(result.stdout)
            self.assertEqual(report['cases'], 7)
            self.assertFalse(report['visual_stereo_validated'])
            self.assertFalse(report['physical_gameplay_validated'])

    def test_canted_scaled_origin_and_tilt_policy(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            result = self.verify(self.fixture(directory, 2), directory)
            self.assertEqual(result.returncode, 0, result.stderr)
            report = json.loads((directory/'report.json').read_text())
            self.assertAlmostEqual(report['results'][0]['eye_separation_m'], .064)

    def test_wrong_canted_orientation_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            capture = run/'x/capture-1.json'
            value = json.loads(capture.read_text())
            value['eye0Rotation'] = [0, 0, 0, 1]
            capture.write_text(json.dumps(value))
            self.assertNotEqual(self.verify(run, directory).returncode, 0)

    def test_consistent_but_frozen_tracking_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            for filename in ('runtime.json', 'capture-1.json'):
                (run/'yaw'/filename).write_bytes((run/'reset'/filename).read_bytes())
            result = self.verify(run, directory)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn('requested pose did not reach runtime', result.stderr)

    def test_missing_independent_eye_transform_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            probe = run/'x/runtime.json'
            value = json.loads(probe.read_text())
            del value['eyeToHead']
            probe.write_text(json.dumps(value))
            self.assertNotEqual(self.verify(run, directory).returncode, 0)

    def test_missing_second_eye_cannot_skip_rotation_check(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            run = self.fixture(directory, 2)
            probe = run/'roll/runtime.json'
            value = json.loads(probe.read_text())
            value['eyeOffsetX'].pop()
            probe.write_text(json.dumps(value))
            self.assertNotEqual(self.verify(run, directory).returncode, 0)


if __name__ == '__main__':
    unittest.main()
