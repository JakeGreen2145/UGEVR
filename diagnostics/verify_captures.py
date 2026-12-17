import json
import argparse
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path
import numpy as np
from PIL import Image

if __package__:
    from .bitmap_storage import bitmap_root
else:
    from bitmap_storage import bitmap_root

if not __debug__:
    raise SystemExit("Verification requires Python assertions. Remove -O or PYTHONOPTIMIZE.")


def requested_pose(case):
    """Independent OpenVR expectations for Test-SimulatedTracking.ps1."""
    pose = np.eye(3, 4)
    pose[1, 3] = 1.7
    if case in ('x', 'y', 'z'):
        pose['xyz'.index(case), 3] += .2 if case == 'y' else .25
    elif case != 'reset':
        i, j, degrees = {'yaw': (2, 0, 30), 'pitch': (1, 2, 20), 'roll': (0, 1, 15)}[case]
        angle = np.deg2rad(degrees)
        pose[i, i] = pose[j, j] = np.cos(angle)
        pose[i, j], pose[j, i] = -np.sin(angle), np.sin(angle)
    return pose

def rotation(q):
    x,y,z,w = q
    assert abs(np.dot(q, q) - 1) < 1e-5, 'invalid rotation quaternion'
    return np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],
                     [2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],
                     [2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description='Check recorded pose/camera transforms; image metrics do not prove visual stereo.')
parser.add_argument('runs', nargs='+')
parser.add_argument('--camera-offset-mm', nargs=3, type=int, metavar=('X','Y','Z'),
                    help='Require an independently specified camera-local offset in millimeters')
parser.add_argument('--tracking-profile', nargs=2, metavar=('UNITS_PER_METER', 'RETAIN_TILT'),
                    help='Require the selected tracking scale and true/false tilt on every pose')
parser.add_argument('--render-scale', type=Decimal, help='Require explicit scale, matching PNG dimensions and runtime projection')
parser.add_argument('--check-left-submission', action='store_true', help='Match Unity left-eye pixels against the native D3D11 submission dump')
parser.add_argument('--check-stereo-submission', action='store_true', help='Match both Unity eyes against native D3D11 dumps and decode both compositor mirrors')
parser.add_argument('--check-depth-slice', action='store_true', help='Require both UI passes, unchanged scene mask, no borrowed layers or scans, and successful restoration')
parser.add_argument('--require-application-focus', action='store_true', help='Require Unity application focus at each captured pose. Does not prove gameplay or input receipt.')
parser.add_argument('--check-early-pose', action='store_true', help='Check pose request ordering and report Unity frame spacing within a single generation')
parser.add_argument('--check-near-planes', nargs=2, type=float, metavar=('EYE','DESKTOP'),
                    help='Require eye projection and restored desktop near distances in Unity units')
parser.add_argument('--output', type=Path, default=root/'evidence'/'capture-verification.json')
parser.add_argument('--check-render-view', action='store_true',
                    help='Also verify pre-render eye centers and report per-axis transform failures at the end')
parser.add_argument('--session-dir', type=Path,
                    help='Match every probe to this controller process and verify original session artifacts')
arguments = parser.parse_args()
session_fields = {}
if arguments.session_dir:
    import yaml
    receipt = yaml.safe_load((arguments.session_dir / 'receipt.yaml').read_bytes())
    pid = int(receipt['process_id'])
    assert pid > 0 and receipt['state'] == 'active' and receipt['rendering_active'] == 'true'
    session_fields = dict(run_id=receipt['run_id'], process_id=pid)
    checked_frames = set()
if arguments.check_render_view:
    if __package__:
        from .measure_simulated_eyes import view_center
    else:
        from measure_simulated_eyes import view_center
transform_failures = []
if arguments.tracking_profile:
    units, tilt = arguments.tracking_profile
    try:
        expected_units = float(units)
    except ValueError:
        parser.error('invalid tracking scale')
    if not 0 < expected_units <= float(np.finfo(np.float32).max) or np.float32(expected_units) == 0:
        parser.error('tracking scale must be a positive finite single')
    if tilt not in ('true', 'false'):
        parser.error('retain tilt must be true or false')
if arguments.check_near_planes and (arguments.render_scale is None or
                                    not all(np.isfinite(v) and v > 0 for v in arguments.check_near_planes)):
    parser.error('--check-near-planes requires positive finite distances and --render-scale')
paths = [root / 'evidence' / name for name in arguments.runs]
reports = []
S = np.diag([1.,1.,-1.])
for path in paths:
    previous = None
    for case in ('x','y','z','yaw','pitch','roll','reset'):
        folder = path / case
        captures = [p for p in folder.glob('capture-*.json') if p.stem[8:].isdigit()]
        assert captures, folder
        pin = folder/'current-frame.txt'
        capture_file = folder / f'capture-{pin.read_text().strip()}.json' if pin.exists() else max(captures,key=lambda p:p.stat().st_mtime)
        captured = json.loads(capture_file.read_text(encoding='utf-8-sig'))
        scheduling = {}
        if arguments.check_early_pose:
            assert captured['earlyPose'] is True
            generation, frame, game, request = (captured[key] for key in
                ('generation', 'vrFrameId', 'gameFrame', 'poseRequestFrame'))
            assert all(type(value) is int for value in (generation, frame, game, request))
            assert generation > 0 and frame > 0 and 0 <= request <= game, (case, 'invalid pose request')
            scheduling['pose_wait_unity_frames'] = game - request
            if previous is not None:
                gen, last_frame, last_game = previous
                assert generation == gen and game - last_game >= frame - last_frame > 0, (case, 'frame sequence')
                assert request > last_game, (case, 'overlapping pose request')
                scheduling['unity_frame_delta'] = game - last_game
                scheduling['vr_frame_delta'] = frame - last_frame
            previous = generation, frame, game
        runtime = json.loads((folder/'runtime.json').read_text(encoding='utf-8-sig'))
        assert runtime['valid'] is True and runtime['serial'] == 'unityvr-diagnostic-simulated-hmd-001'
        if arguments.session_dir:
            assert runtime['focusProcess'] == runtime['lastRenderer'] == pid, (case, 'wrong session renderer')
            frame = captured['frame']
            assert type(frame) is int and frame > 0 and frame not in checked_frames, (case, 'invalid or reused frame')
            checked_frames.add(frame)
            # The sweep is a copy. Bind its receipt to the session and check
            # the original PNG, diagnostic and compositor files from now on.
            folder = arguments.session_dir / 'UnityVR-evidence'
            assert capture_file.read_bytes() == (folder / f'capture-{frame}.json').read_bytes(), (
                case, 'capture differs from original session')
        assert len(runtime['eyeOffsetX']) == 2, 'expected two runtime eyes'
        raw = np.asarray(runtime['transform']).reshape((3,4))
        assert np.max(np.abs(raw - requested_pose(case))) < 2e-5, (case, 'requested pose did not reach runtime')
        expected_position = S @ raw[:,3]
        expected_rotation = S @ raw[:,:3] @ S
        head = np.asarray(captured['headPosition'])
        head_rotation = rotation(captured['headRotation'])
        assert np.max(np.abs(head-expected_position)) < 1e-5, (case,'runtime translation')
        assert np.max(np.abs(head_rotation-expected_rotation)) < 2e-5, (case,'runtime orientation')
        assert captured['gameCameraRestored'] is True, (case,'camera not restored')
        base = np.asarray(captured['basePosition'])
        base_rotation = rotation(captured['baseRotation'])
        version = captured.get('evidenceVersion', 1)
        assert version in (1, 2), ('unsupported capture schema', version)
        scale = captured.get('unitsPerMeter', 1.)
        assert type(scale) in (float, int) and np.isfinite(scale) and scale > 0
        if arguments.tracking_profile:
            assert version == 2 and 'unitsPerMeter' in captured, (case, 'missing tracking evidence')
            assert np.float32(scale) == np.float32(expected_units), (case, 'tracking scale mismatch', scale)
            assert captured['retainGameTilt'] is (tilt == 'true'), (case, 'tracking tilt mismatch')
        center = np.asarray(captured.get('originPosition', [0,1.7,0]))
        origin_rotation = rotation(captured.get('originRotation', [0,0,0,1]))
        if version == 2 and not captured['retainGameTilt']:
            forward = base_rotation[:,2]
            if forward[0]**2 + forward[2]**2 < 1e-12:
                right_axis = base_rotation[:,0]
                yaw = np.arctan2(-right_axis[2], right_axis[0])
            else:
                yaw = np.arctan2(forward[0], forward[2])
            base_rotation = rotation([0,np.sin(yaw/2),0,np.cos(yaw/2)])
        offset = captured.get('cameraOffsetMm', [0, 0, 0])
        assert isinstance(offset, list) and len(offset) == 3 and all(type(v) is int and abs(v) <= 10000 for v in offset)
        if arguments.camera_offset_mm is not None:
            assert captured.get('cameraOffsetMm') == arguments.camera_offset_mm, (case, 'camera offset mismatch', offset)
        viewpoint = base + base_rotation @ (np.array(offset) * (scale / 1000))
        reference = base_rotation @ origin_rotation.T
        if version == 2:
            assert len(runtime.get('eyeToHead', [])) == 2, 'Version 2 needs two independently probed eye transforms.'
            assert captured['vrFrameId'] > 0 and captured['generation'] > 0
        errors=[]
        views = []
        for eye,lateral in enumerate(runtime['eyeOffsetX']):
            eye_raw = np.asarray(runtime['eyeToHead'][eye]).reshape((3,4)) if version == 2 else None
            eye_position = S @ eye_raw[:,3] if version == 2 else np.asarray([lateral,0,0])
            eye_rotation = S @ eye_raw[:,:3] @ S if version == 2 else np.eye(3)
            expected_eye = viewpoint + reference @ ((head - center + head_rotation @ eye_position) * scale)
            error = np.max(np.abs(expected_eye - captured[f'eye{eye}Position']))
            tolerance = max(2e-5, float(np.max(np.abs(expected_eye))) * 2e-7)
            within_tolerance = error < tolerance
            if not arguments.check_render_view:
                assert within_tolerance, (case,'eye transform',error)
            # A large altitude must not mask a lateral miss near the origin.
            transform = captured[f'eye{eye}Position']
            if arguments.check_render_view:
                assert version == 2
                observed = view_center(captured, eye, reference @ head_rotation @ eye_rotation)
                np.testing.assert_allclose(observed, expected_eye, atol=2e-5, rtol=2e-7,
                                           err_msg=f'{case} eye {eye} pre-render position')
                views.append(observed)
                if not within_tolerance or not np.allclose(transform, expected_eye, atol=2e-5, rtol=2e-7):
                    transform_failures.append(dict(run=path.name, case=case, eye=eye, error=float(error)))
            else:
                np.testing.assert_allclose(transform, expected_eye, atol=2e-5, rtol=2e-7,
                                           err_msg=f'{case} eye {eye} per-axis position')
            assert np.max(np.abs(rotation(captured[f'eye{eye}Rotation']) - reference@head_rotation@eye_rotation)) < 2e-5
            errors.append(float(error))
        ipd = float(np.linalg.norm(np.asarray(captured['eye0Position']) - captured['eye1Position']))
        if version == 2:
            expected_ipd = np.linalg.norm(S @ (np.asarray(runtime['eyeToHead'][0]).reshape((3,4))[:,3] - np.asarray(runtime['eyeToHead'][1]).reshape((3,4))[:,3])) * scale
        else:
            expected_ipd = .064
        assert abs(expected_ipd / scale - .064) < 1e-5, (case, 'unexpected simulated IPD')
        assert abs(ipd-expected_ipd) < tolerance*2, (case,'eye separation',ipd)
        left=np.asarray(Image.open(folder/f"eye-0-{captured['frame']}.png").convert('RGB'),dtype=np.float32)
        right=np.asarray(Image.open(folder/f"eye-1-{captured['frame']}.png").convert('RGB'),dtype=np.float32)
        assert left.shape == right.shape, (case, 'different eye dimensions')
        mirrors = {}
        for side, eye in [('left', left), ('right', right)]:
            if not (arguments.check_stereo_submission or (side == 'left' and arguments.check_left_submission)):
                continue
            # Native BMP rows run in the opposite direction from Unity ReadPixels.
            mirror_path = bitmap_root(folder) / f"compositor-{side}-{captured['frame']}.bmp"
            with Image.open(str(mirror_path)+'-submitted.bmp') as submitted:
                assert np.array_equal(eye, np.asarray(submitted.convert('RGB'))[::-1]), (case, side+' submission mismatch')
            if arguments.check_stereo_submission:
                # The compositor can return an earlier frame.
                with Image.open(mirror_path) as mirror:
                    mirror.load()
                    mirrors[side] = dict(size=mirror.size, extrema=mirror.convert('RGB').getextrema())
        if arguments.require_application_focus or arguments.check_depth_slice or arguments.render_scale is not None:
            diagnostics = folder / f"capture-diagnostics-{captured['frame']}.json"
            details = json.loads(diagnostics.read_text(encoding='utf-8-sig'))
            assert details['gameFrame'] == captured['gameFrame']
            if arguments.require_application_focus and details.get('applicationFocused') is not True:
                raise ValueError(f"{path.name} {case} frame {captured['frame']} lacks confirmed Unity application focus")
        if arguments.check_depth_slice:
            ui = details['overlayCapture']
            assert ui['depthSlice'] is True and ui['afterImageEffects'] is True and ui['selectedCount'] > 0
            assert ui['originalMask'] == ui['appliedMask'] and ui['isolatedLayer'] == -1 and ui['isolatedObjectCount'] == 0
            assert ui['restorationConflicts'] == ui['unexpectedGeometryChanges'] == 0
            timing = ui['wallTiming']
            assert timing['scans'] == [] and timing['droppedScans'] == 0, (case, 'unexpected layer scans')
            renders = timing['cameraRenders']
            assert [r['eye'] for r in renders] == [0, 1]
            assert all(r[key] is True for r in renders for key in ('gameAttempted','gameReturned','uiAttempted','uiReturned')), (case, 'incomplete UI pass')
        if arguments.render_scale is not None:
            factor = arguments.render_scale
            assert Decimal('0.25') <= factor <= 2 and Decimal(captured['renderScale']) == factor
            expected = tuple(int((factor * runtime[key]).to_integral_value(rounding=ROUND_HALF_UP))
                             for key in ('width', 'height'))
            assert expected == (captured['eyeWidth'], captured['eyeHeight']) == left.shape[1::-1], (case, 'eye dimensions')
            if arguments.check_near_planes:
                near, desktop = arguments.check_near_planes
                camera, = [c for c in details['cameras'] if c['name'] == details['selectedCamera']]
                assert np.isclose(camera['near'], desktop, rtol=2e-6, atol=0), (case, 'desktop near clip')
                far = camera['far']
                assert np.isfinite(far) and far > max(near, desktop)
                # Unity's CPU projection precedes any graphics API depth conversion.
                depth = [0, 0, -(far+near)/(far-near), -2*far*near/(far-near)]
            for eye in (0, 1):
                projection = details['projectionRaw'][eye]
                assert projection['eye'] == eye
                actual = np.asarray(projection['beforeRenderCallback'])
                reference_matrix = np.asarray(runtime['projectionRaw'][eye]['runtimeMatrixAtNear1Far2500']).reshape(4, 4)
                # Near/far and depth conventions may differ. Compare FOV, offsets and perspective divide.
                assert actual.shape == (4, 4) and np.allclose(actual[[0, 1, 3]], reference_matrix[[0, 1, 3]],
                                                             rtol=0, atol=2e-5), (case, eye, 'eye projection')
                if arguments.check_near_planes:
                    assert np.allclose(actual[2], depth, rtol=2e-6, atol=1e-8), (case, eye, 'eye clip depth')
        if views:
            view_ipd = float(np.linalg.norm(views[0] - views[1]))
            assert abs(view_ipd - expected_ipd) < tolerance*2, (case, 'rendered eye separation', view_ipd)
            scheduling['render_view_separation_m'] = view_ipd / scale
        image_difference = float(np.mean(np.abs(left-right)))
        reports.append(dict(game=path.name,case=case,frame=captured['frame'],
            eye_width=left.shape[1],eye_height=left.shape[0],projection_checked=arguments.render_scale is not None,
            left_submission_checked=arguments.check_left_submission or arguments.check_stereo_submission,
            stereo_submission_checked=arguments.check_stereo_submission, mirrors=mirrors,
            application_focus_required=arguments.require_application_focus,
            tracking_profile_checked=bool(arguments.tracking_profile),
            camera_offset_mm=offset,camera_offset_checked=arguments.camera_offset_mm is not None,
            units_per_meter=scale,retain_game_tilt=captured.get('retainGameTilt'),
            depth_slice_checked=arguments.check_depth_slice,
            checked_near_planes=arguments.check_near_planes,
            camera_restored=True,evidence_version=version,eye_separation_m=ipd/scale,eye_position_error_m=max(errors)/scale,
            left_right_image_mean_absolute_difference=image_difference,
            image_luma_mean=float(left.mean()), **scheduling))
output=arguments.output
scope=dict(scope='recorded_pose_and_camera_restoration',visual_stereo_validated=False,physical_gameplay_validated=False)
summary = dict(passed=not transform_failures, cases=len(reports), **scope, **session_fields)
if arguments.check_render_view:
    summary.update(render_views_passed=True, transform_eye_failures=len(transform_failures))
output.write_text(json.dumps(dict(results=reports, transform_failures=transform_failures, **summary), indent=2))
print(json.dumps(dict(output=str(output), **summary)))
if transform_failures:
    raise SystemExit(1)
