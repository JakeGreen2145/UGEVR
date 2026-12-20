# Disco Elysium IL2CPP admission excerpt

**Launch remains unsupported.** The retained 2026-12-19 report identifies
x64 IL2CPP content, UnityPlayer 2020.3.12.45766 and metadata version 27.
The native export pair was present. All eight selected loader files were
absent and the controller returned `il2cpp_host_unavailable`.

The [four-input inventory](il2cpp-candidate-inventory.md) and the retained
report have the same recomputed `offline_evidence.identity_sha256` of
`8efa6ea8e8b348a048c15a9fe6e0c90d4fae8c942d71c3d5e4afba8394b6d96d`.
This review used the report from `ef81d879` without reopening the installation.
The [manifest comparison](il2cpp-renderer-candidates.md) prioritizes this
build for investigation. It cannot confirm Built-in rendering, Linear color,
D3D11, camera ownership or an inactive XR runtime.

## Record the adapter refusal offline

Run the report-only command with the exact retained JSON from `ef81d879`.

~~~powershell
python -B scripts/inspect_il2cpp.py --disco-capabilities-report <absolute-retained-report.json>
~~~

The raw report SHA-256 is
`f1d8629265f18f2c1fd341c960f0878ea07fff346ecf2cadd29878588c151774`.
The command also rechecks the four-input identity, native version, x64
evidence, v27 header and absent wrapper. It refuses reserialized reports
and different build revisions. It reads only the approved report bytes
and leaves recorded installation paths unopened.

The record lists all 42 distinct host signatures across camera selection
and pose, eye draw, target restoration, object lifetime, scheduler and
scene callbacks. Every wrapper body is unknown and native implementation
is unobserved. The controlled camera paths cannot select a retained
fallback for this build. Even the recurring pre-render dispatcher,
callback add/remove path, target setters and command submission remain
unresolved.

The [cooperative legacy reader](../adapters/Il2Cpp/RetainedApi.cs) can
select either `Input.GetKey(KeyCode)` or `Input.GetKey(string)` when it
has exact retained body evidence. Both are outside this report's
CoreModule inventory. The capability record disables that alternative
and leaves title input unobserved. The [hosted stereo adapter](../adapters/Il2CppHostedStereo/Plugin.cs)
uses its controlled OpenXR host inside the chart. That path supplies no
evidence of a Disco input receiver or permission to start the title.

The next decisive input is attributable CoreModule interop, applicable
input interop and the matching native producer evidence for this build.
Until then, unavailable evidence blocks camera and input selection.

## Per-signature evidence

Every row below has the same three reported values. **Wrapper body**
is `unknown`, **generated C++** is `not_supplied` and **observation** is
`unknown`. The right column explains why the controlled renderer checks
each signature. It describes no observed game behavior.

| Row | Exact inspector signature | Renderer prerequisite |
| ---: | --- | --- |
| 1 | ``UnityEngine.Camera UnityEngine.Camera::get_main()`` | Select and recheck the main desktop camera. |
| 2 | ``System.Boolean UnityEngine.Object::op_Equality(UnityEngine.Object,UnityEngine.Object)`` | Compare Unity objects, including destroyed-camera and eye identity checks. |
| 3 | ``UnityEngine.Vector3 UnityEngine.Transform::get_position()`` | Read and recheck the source camera position between eyes. |
| 4 | ``UnityEngine.Quaternion UnityEngine.Transform::get_rotation()`` | Read and recheck source orientation between eyes. |
| 5 | ``System.Void UnityEngine.Camera::Render()`` | Render the private eye camera synchronously. |
| 6 | ``System.Void UnityEngine.Camera::CopyFrom(UnityEngine.Camera)`` | Copy the desktop camera configuration to a private eye. |
| 7 | ``System.Void UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)`` | Engine dispatch for the pre-render validation callback. |
| 8 | ``UnityEngine.Camera/CameraCallback UnityEngine.Camera::get_onPreRender()`` | Read the callback field when combining or removing the eye validator. |
| 9 | ``System.Void UnityEngine.Camera::set_onPreRender(UnityEngine.Camera/CameraCallback)`` | Write the callback field to install or remove the validator. |
| 10 | ``System.IntPtr UnityEngine.Texture::GetNativeTexturePtr()`` | Obtain and recheck native bootstrap and eye texture pointers. |
| 11 | ``System.Void UnityEngine.Rendering.CommandBuffer::.ctor()`` | Allocate the command buffer for frame submission or drain. |
| 12 | ``System.Void UnityEngine.Rendering.CommandBuffer::Dispose()`` | Release the buffer at the end of the hosted command scope. |
| 13 | ``System.Void UnityEngine.Rendering.CommandBuffer::Dispose(System.Boolean)`` | Check the disposal implementation path separately from the public call. |
| 14 | ``System.Void UnityEngine.Rendering.CommandBuffer::IssuePluginEventAndData(System.IntPtr,System.Int32,System.IntPtr)`` | Record the native render event with its ticket and data pointer. |
| 15 | ``System.Void UnityEngine.Graphics::ExecuteCommandBuffer(UnityEngine.Rendering.CommandBuffer)`` | Submit the recorded buffer to Unity. |
| 16 | ``System.Void UnityEngine.SceneManagement.SceneManager::Internal_ActiveSceneChanged(UnityEngine.SceneManagement.Scene,UnityEngine.SceneManagement.Scene)`` | Dispatch an active-scene change to invalidate the selection. |
| 17 | ``System.Void UnityEngine.SceneManagement.SceneManager::Internal_SceneUnloaded(UnityEngine.SceneManagement.Scene)`` | Dispatch an unload so the owner can invalidate a camera in that scene. |
| 18 | ``System.Void UnityEngine.SceneManagement.SceneManager::add_activeSceneChanged(UnityEngine.Events.UnityAction`2<UnityEngine.SceneManagement.Scene,UnityEngine.SceneManagement.Scene>)`` | Subscribe to active-scene changes. |
| 19 | ``System.Void UnityEngine.SceneManagement.SceneManager::remove_activeSceneChanged(UnityEngine.Events.UnityAction`2<UnityEngine.SceneManagement.Scene,UnityEngine.SceneManagement.Scene>)`` | Remove the active-scene subscription on setup failure or disposal. |
| 20 | ``System.Void UnityEngine.SceneManagement.SceneManager::add_sceneUnloaded(UnityEngine.Events.UnityAction`1<UnityEngine.SceneManagement.Scene>)`` | Subscribe to scene unloads. |
| 21 | ``System.Void UnityEngine.SceneManagement.SceneManager::remove_sceneUnloaded(UnityEngine.Events.UnityAction`1<UnityEngine.SceneManagement.Scene>)`` | Remove the unload subscription on disposal. |

Rows 1–10 cover [camera selection](../src/CameraLifetime.cs) and
[eye rendering](../src/OpenXRBuiltInEyes.cs). Rows 7, 16 and 17 describe
engine dispatch. Rows 8–9 are generated accessors for a callback field
and have no corresponding C++ methods. The [hosted adapter](../adapters/Il2CppHostedStereo/Plugin.cs)
calls parameterless disposal. The [scheduler](../src/OpenXRD3D11Scheduler.cs)
binds rows 14–15 together. The [hosted build](../diagnostics/Il2CppHostedStereo/build.py)
retains converted delegates for matching removal in rows 18–21.

## Hosted groups

All four groups report `wrapper_status=unavailable`,
`reason=core_wrapper_unavailable` and `native_callability=unobserved`.

| Group | Requirements | Relationship to the 21 rows |
| --- | ---: | --- |
| `render_targets` | 20 | Row 10 plus 19 checks for texture limits, construction, state, binding, restoration and release |
| `object_lifetime` | 2 | Two additional checks for hide flags and single-argument destruction |
| `render_scheduler` | 5 | Rows 11–15 |
| `scene_callbacks` | 6 | Rows 16–21 |

The [inspector lists](../controller/UGEVR.Controller/InteropInspection.cs)
cover 42 distinct signatures after overlap. This selection cannot certify
every renderer dependency or safe teardown.

## What would resolve the gap

The retained report identifies the build. It contains no declaration
tables, and the [temporary input copies](il2cpp-candidate-inventory.md)
were removed. The approved local header and cooperative camera evidence
cover 2019.4.31f1 only. The recorded asset tag for this candidate is
`2020.3.12f1`. Version 27 alone cannot select a table layout.

Two separate inputs would make a declaration comparison feasible.

1. Qualify a reader against attributable 2020.3.12f1 metadata definitions
   and a known cooperative build from that revision. Verify table ranges,
   nested owners and type-index joins against known declarations.
2. For this exact candidate, independently verify an authorized metadata
   copy against the original metadata digest within the four-file record.
   A cooperative sample cannot supply the candidate's declarations.

The [synthetic admission control](../tests/test_il2cpp_admission.py)
uses the recorded native revision and a version 27 header. Even with
four matching input hashes and a readable test wrapper it expects
`unsupported_layout`, preserves wrapper observations and leaves method
bodies, stripping, callability and delivery unknown. This control uses
synthetic data only.

The interop artifact was absent. The [admission reader](il2cpp-admission.md)
needs a readable, build-matched `BepInEx/interop/UnityEngine.CoreModule.dll`
to distinguish a missing declaration from a throwing stub or an invocation
marker. A scripting manifest naming CoreModule supplies none of that IL.
No signature is confirmed stripped.

The retained report predates the [source reader check](il2cpp-admission.md#check-the-generated-source-reader).
Applying that check to the saved version evidence gives
`unsupported_unity_version` for Unity 2020.3.12. With no original supplied,
the result remains `not_supplied`. No attributable Disco Elysium wrapper or
original CoreModule fragments were found in the project inputs reviewed.
The controlled chart and synthetic test wrappers cannot fill that gap.

For native evidence, obtain independently attributable producer output
for the same build and verify a reader against that emitter before
interpreting the output. Even matching source markers would leave runtime
callability and callback delivery unverified.
