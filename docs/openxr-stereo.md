# OpenXR predicted stereo camera math (#43)

`OpenXRStereo` converts one successful `OpenXRD3D11Handoff.Take` prediction into
a value snapshot. It retains the original frame ID and target dimensions. This
is managed math only. No injector call site, render scheduling or native
submission is enabled here.

## Camera integration

1. Construct one pair per prediction. Use `pair.Head` in place of the tracked
   head for initial position/yaw calibration and subsequent recenter commands.
   Leave the origin intact across ordinary frames. The handoff supplies no
   separate head pose, so this is the midpoint of view positions and the
   shortest-arc midpoint of their normalized orientations. It approximates
   the head for calibration and shared overlays. It cannot recover an
   anatomical pivot or distinguish common optical tilt from head tilt.
2. Use `pair.ComposeEye(i, anchor, origin, unitsPerMeter, retainGameTilt)`
   with the same camera and calibration state for left (0) and right (1).
   This delegates to `TrackingMath.ComposeEye`, including the millimeter camera
   offset, horizon, yaw and game tilt policy. The result is a Unity world pose.
   OpenXR positions already include eye separation. Reflection across Z maps
   position to (x,y,-z) and quaternion to (-x,-y,z,w). Applying the inverse
   midpoint pose to each reflected view yields `pair[i].EyeToHead` in meters,
   including cant. Recomposition recovers the original view before game
   calibration. Never add another IPD or OpenVR transform.
3. Obtain `pair[i].Frustum(near, far)` for each camera's current clip distances
   in game units. OpenXR signed angles in radians become tangents in left,
   right, down, up order. The last two match the existing raw -Y and +Y
   tangent slots. Use the returned left, right, bottom, top, near and far
   with Unity's `Matrix4x4.Frustum`. Preserve Unity's camera-space Z and GPU
   conversion. The current `EyeCameraProjection` accepts only
   `StereoOptics.Eye`. A future integration can share its matrix, FOV and
   overlay handling at the `EyeFrustum` boundary.
4. Keep the original prediction identity for the handoff owner. Conversion
   assumes a valid current prediction and does no generation, dimension,
   tracking-state or resource checks. Invalid positions, degenerate or
   nonfinite orientations, unordered angles or angles outside the open
   interval (-pi/2, pi/2) throw `ArgumentException`. Clip validation occurs
   on frustum creation. The caller owns skip/cleanup on failure.

## Isolated checks

Run `./scripts/Test-OpenXRStereo.ps1` on Windows with the .NET Framework 4
compiler. The script compiles the production managed sources in isolation
and runs without loading a native XR library. Known transforms cover mixed
axes, opposite quaternion signs, asymmetric bounds, independent clip planes,
recenter, scale, offset and tilt. The five recorded simulation fixtures
(quest3, quest2, quest3s, index and frame) supply yaw-only eye matrices and
raw bounds for synthetic predictions. The checks compare against the original
matrix columns and translations, including Index cant. These checks provide
no live Unity, runtime, graphics, optical or hardware evidence.
