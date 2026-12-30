# Installed-player inspection

`inspect` reads the explicitly selected Windows executable and known adjacent Unity artifacts. It creates no session, executes no target code, initializes no VR SDK and does not require Frame Testbench. It writes no cache, configuration or repair. The controller uses the same inspection logic during player launch.

```powershell
scripts/UGEVR.ps1 inspect --game-exe 'X:\Games\Example\Example.exe'
scripts/UGEVR.ps1 inspect --game-exe 'X:\Games\Example\Example.exe' --format json
```

The default is nested YAML 1.2 with JSON-quoted strings. `--format json` serializes the same report. Both use integer `schema_version: 1`. Output is local and includes the installation root and relative artifact paths. Redirect it to a file explicitly when retention is needed.

## Engine adapter preflight

`engine_adapter.route` identifies the next action for the inspected backend. Both the frontend and controller use the same adapter fingerprint and loader policy. A candidate route identifies the engine even when its installed loader prevents launch. Check `engine_adapter.launch_supported` and `loader.intended_product` together. Launch still validates the actual payload before creating a session. A `mono_candidate` requires a native x64 or x86 executable, complete inventory, unambiguous Mono evidence, no detected version or loader conflict and one game-owned engine assembly with these public declarations.

| Report key | Required declaration |
| --- | --- |
| `camera_render` | Instance `void UnityEngine.Camera.Render()` |
| `camera_main` | Static getter `UnityEngine.Camera UnityEngine.Camera.get_main()` |
| `object_equality` | Static `bool UnityEngine.Object.op_Equality(Object, Object)` |
| `camera_set_target_texture` | Instance `void UnityEngine.Camera.set_targetTexture(RenderTexture)` |
| `camera_set_projection_matrix` | Instance `void UnityEngine.Camera.set_projectionMatrix(Matrix4x4)` |

Modular players use `UnityEngine.CoreModule`. Monolithic Unity 5.2 through 5.6 and 2017.1 players use `UnityEngine.dll` and require an [optional injector](openxr-d3d11-host.md#unity-payload-selection) compiled against that exact assembly. The controller checks the engine hash embedded in the injector before deployment. A successful inspection cannot establish that this payload is present or that it can render a frame.

For Unity 4.x through 5.2, `engine_adapter.legacy_render_bridge` checks
the game-owned engine assembly for two public declarations. Unity 5.2
requires both. Earlier players remain unsupported.

| Report key | Required declaration |
| --- | --- |
| `gl_issue_plugin_event` | Static `void UnityEngine.GL.IssuePluginEvent(IntPtr, int)` |
| `texture_get_native_texture_ptr` | Instance `IntPtr UnityEngine.Texture.GetNativeTexturePtr()` |

On earlier players the inspector also records `gl_issue_plugin_event_legacy`
in `observed` if the engine declares public static
`void UnityEngine.GL.IssuePluginEvent(int)`. Its absence does not add a
requirement. Its presence cannot satisfy the targeted callback check.
The [experimental integer-event bridge](contributor-build.md#experimental-integer-event-bridge)
needs exclusive event delivery and a Unity-owned D3D11 device. An offline
inspection cannot verify either condition. For an eligible early Mono
version, `engine_adapter.experimental_mono_profile` names an offline build
profile when the inspector finds the integer event, native texture pointer,
camera operations including `CopyFrom`, and object equality in one engine
assembly. This hint leaves the launch refusal and deployment selection intact.

The inspector checks public types, calling convention, parameter types and return type using metadata. It does not invoke these methods. Missing declarations indicate a gap in this route. They do not prove stripping or rule out other adapters. `mono_wrappers` and `interop_wrappers` list their sources separately. An interop DLL cannot supply missing game-owned methods. Native export markers, AOT implementations and native callability remain distinct observations.

Both Mono renderers assign an eye texture and projection before drawing. A player
can retain `Render()` while omitting one of the setters. Either missing setter
blocks the Mono route. For a `mono_wrapper_gap` with one game-owned engine
assembly, `engine_adapter.mono_stereo_camera` reports these three declarations
and `CopyFrom(Camera)`. Only some paths copy a camera, so missing `CopyFrom`
alone does not block launch. For modular Mono wrapper gaps,
`engine_adapter.mono_openvr_bridge` also reports the targeted plugin event
and native texture pointer separately. Restoring a camera method cannot
replace missing texture or event APIs. The separate interop diagnostic checks the first
three rows of the table. Inspection does not verify every graphics or plugin
event API used at runtime.

For a modular Mono project you can rebuild, [generate Unity linker
preservation rules](unity-linker.md) and verify the resulting player against
the injector's actual references. Adding rules to an installed build cannot
restore stripped APIs.

Read `engine_adapter.il2_cpp.native_runtime_readiness` for missing direct-call exports, detected runtime DLLs and `shipped_xr_plugins`. Shipped OpenXR and OpenVR binaries are advisory. The native player checks Unity's active XR device and the XR Management active loader when those APIs are available. It refuses a second VR session if either is active. Stripped APIs can limit that check.

The nested `il2_cpp.launch_supported` mirrors the shared decision for an `il2cpp_candidate`. It requires the direct-call exports and metadata, compatible architecture, a complete inventory, and an eligible loader state. The controller checks the actual native payload separately. A `ready` runtime inventory cannot prove that a game calls the loader, that the render pipeline supports camera rendering, or that a headset will receive frames.

The eight binary hashes for BepInEx Unity.IL2CPP win-x64 6.0.0-be.794+54792c7 remain diagnostic. `missing_loader_files` lists absent files and `unverified_loader_files` lists changed, unreadable or uninspected files. The native payload runs without BepInEx, CoreCLR or Il2CppInterop in the player process.

| Refusal | Next action |
| --- | --- |
| `architecture_unsupported` or `architecture_conflict` | Use matching x64 or x86 Windows player, loader and runtime modules from one build. |
| `mono_legacy_api_gap` | Check the engine version and `legacy_render_bridge.missing`. Unity 5.2 requires the targeted callback and native texture pointer. Unity 5.1 and earlier lack a supported path. |
| `il2cpp_metadata_unavailable` | Check access to the matching `<game>_Data/il2cpp_data/Metadata/global-metadata.dat` and inspect again. |
| `il2cpp_exports_unavailable` or `il2cpp_unconfirmed` | Verify the original GameAssembly and metadata together. Filenames alone cannot identify the backend. |
| `backend_conflict` | Select a clean build. Partial IL2CPP files or a hosted IL2CPP loader also prevent automatic Mono selection. |
| `loader_conflict` | Review the loader installation. An interop CoreModule or Il2CppInterop dependency without its IL2CPP host blocks Mono deployment. Shared proxy, Harmony, CoreCLR and generic BepInEx files alone do not identify IL2CPP. |
| `il2cpp_host_unavailable` | Check missing native exports, refused artifacts and version conflicts. Leave existing loaders intact. |

The optional `engine_adapter.openxr_scheduler` field reports the [D3D11 scheduler](openxr-d3d11-scheduler.md) declarations separately. It requires one game-owned engine assembly for attribution. The inspector looks for public instance `void UnityEngine.Rendering.CommandBuffer.IssuePluginEventAndData(IntPtr, int, IntPtr)` and public static `void UnityEngine.Graphics.ExecuteCommandBuffer(CommandBuffer)` using that same local buffer type. Missing or ambiguous evidence leaves the OpenVR route decision unchanged. Both declarations still require runtime verification.

`inputs_sha256` covers the versioned, ordinally sorted inventory of observed relative paths, roles and file hashes excluding configuration files. Incomplete inventories have no fingerprint. This identifies inspected input bytes before deployment. It cannot certify the loaded runtime or dependencies outside the discovery scope. Review `next_step` and the artifact list before using a previously recorded fingerprint with `launch --expected-adapter-sha256 HASH`.

## Evidence and interpretation

`selected_executable` records SHA-256, size, PE machine, optional-header format and image kind. Managed images also expose metadata assembly identity, version, MVID and COR architecture flags. These are file observations. They do not establish the architecture of a future running process. A managed launcher requires separate validation. The controller records the native player architecture in `engine_adapter.player_architecture`.

Every artifact has a role and a state: `observed`, `absent`, `inaccessible`, `malformed` or `refused`. Failures have stable reason codes. An unreadable file is not reported absent. Hashing and parsing share one opened read-only handle with `FileShare.Read`. Length and modification-time checks detect some concurrent changes. This does not prevent hostile filesystem replacement races or prove that the installation was observed atomically.

The engine interpretation is a candidate only when managed metadata identifies `UnityEngine` or `UnityEngine.CoreModule`, or an adjacent `UnityPlayer.dll` has a structurally valid `UnityMain` export entry. Version evidence retains its artifact, source and original value. Sources are the fixed product version from a PE version resource and file/informational attributes in an identified engine assembly. Numeric product versions do not imply Unity release tags. Placeholder `0.0.0` versions retain their evidence but do not select a version family. Disagreeing families or release tags remain conflicting. This command does not scan arbitrary binary strings or parse Unity serialized assets, so exact engine versions can remain unknown.

Older monolithic players may embed the engine version in the executable. The inspector accepts this evidence for Unity 4.x, 5.x and 2017.1 when the matching data directory has an architecture-matched Mono runtime and a managed `UnityEngine` assembly without CoreModule. If an adjacent `UnityPlayer.dll` has a different engine version, inspection reports a conflict unless that module can be attributed to a sibling player. The issue `unity_player_module_belongs_to_sibling` means another native executable matches the DLL's architecture and full fixed version and has its own CoreModule. Those files remain in the fingerprint, while the selected player supplies the engine version.

Mono evidence requires named `mono_get_root_domain` and `mono_runtime_invoke` export entries in an inspected runtime DLL. Older executables may export zero-filled pointer slots with those names. The inspector ignores those slots. IL2CPP evidence requires `il2cpp_domain_get` and `il2cpp_runtime_invoke` export entries plus the metadata magic and bounded header version. A filename alone supplies neither conclusion. The export entry must have a valid ordinal and image address, and retained API markers require file-backed addresses. Exported data may use virtual zero-fill. Export presence never proves a callable implementation or active backend. The metadata header check does not validate all IL2CPP tables.

When both runtimes are present, inspection keeps both evidence flags. The
issue `dual_runtime_il2cpp_player` records a narrow exception to
`backend_conflict`. The native executable must directly import `UnityMain`
or `UnityMain2` from the adjacent `UnityPlayer.dll`, which must export the
matching entry point. Both images must have matching fixed versions and
architecture-specific Unity CodeView build identifiers for IL2CPP. This
evidence describes the build, not the publisher. The full IL2CPP preflight,
architecture, loader and inventory checks still apply. A missing, malformed
or contradictory identifier leaves mixed evidence unresolved.

Native files without a CLR header in the top level of `Managed` cannot
supply managed assembly versions. If only the contents of a version block
are malformed, `pe.version_resource_issue` records the defect and the file
contributes no versions. Inspection still verifies the file hash, PE structure,
resource directory, sizes and backing of every version block. CLR assemblies
and other inspection roles retain strict version validation.

Pipeline output retains identified Core/URP/HDRP runtime assemblies and references to those assembly identities. It does not inspect every retained type or establish the active render pipeline. Missing package evidence does not prove Built-in. Graphics API, runtime Unity version, VR state, callable implementations and adapter compatibility remain unobserved. `runtime_support_established`, `tested_compatibility_established` and `writes_performed` are always false.

Known loader files are inventoried and hashed. Managed BepInEx and MelonLoader identities together produce `potential_loader_conflict`. Presence never authorizes reuse or repair. Native proxy filenames do not identify their implementation. The command chooses no conflict remedy.

### Choose the matching loader

For an existing BepInEx 5 installation, developers can
[check loader references offline](contributor-build.md#existing-mono-loader-reference-checks).
The check leaves the existing deployment policy in place.

Read `engine_adapter.route`, `loader.intended_product` and
`loader.product.state` together. A Managed directory alone does not select
Mono. The controller looks for a native runtime DLL exporting both Mono
entry points, checks the player architecture and rejects competing IL2CPP
evidence. The loader inventory is independent of this backend decision.

* For a clean Mono candidate, supply the [development distribution](development-distribution.md).
  `mono_pinned` requires the Windows x64 BepInEx 5.4.23.5 proxy,
  Doorstop version and configuration, and all core DLL hashes from the
  pinned release. The launch payload also needs the UnityVRInjector
  assembly. This identity check does not authenticate arbitrary plugin code.
* For `il2cpp_candidate`, the intended product is `UGEVR_IL2CPP_native_x64` or `UGEVR_IL2CPP_native_x86`.
  The loader product state is `il2cpp_candidate` for a clean player or a
  recognized BepInEx 6 IL2CPP or Unhollower host, and `il2cpp_native` for
  the UGEVR version proxy. The launcher verifies the selected payload and
  deployment scripts against the distribution manifest. It leaves existing
  Doorstop files, managed plugins and configuration in place.
* For `partial_or_unknown`, `mixed_or_foreign` or `incomplete`, preserve
  the existing files and inspect a clean copy. Review `missing` and
  `mismatched`. Explicit replacement options cannot bypass the product check.

For both backends the controller checks the target and payload
before creating the session, repeats the checks under the directory lease
and checks the deployed loader before process start. It rejects backend files
in a distribution and compares player and runtime hashes again after deployment,
even when the executable itself is unchanged. Prepared players use
the adjacent loader. Development helpers with no UnityPlayer or loader
artifacts retain their existing test path. The offline deployment control
deliberately trips the executable pin before startup and checks restoration
of every original file. It does not establish live loader initialization.

### Experimental native IL2CPP sessions

The desktop launcher selects `payload-il2cpp/` for x64 or `payload-il2cpp-x86/`
for x86 and keeps the player's default graphics API (D3D11 or D3D12).
For controller launches, pass that directory as `--distribution-root`.
The player, UnityPlayer, GameAssembly and payload DLLs must match in architecture.
An x86 player needs the x86 Visual C++ runtime and a compatible 32-bit VR runtime.

The deployment receipt covers `version.dll` beside the executable and the private
player, stereo, OpenXR and OpenVR DLLs in `UGEVR/`. The controller stages
`UgevrUnityD3D12.dll` under the player's `_Data/Plugins/x86/` or
`_Data/Plugins/x86_64/` directory. Native deployment restores the plugin and
any session changes to `boot.config` on exit. It preserves an existing XR pre-init provider.

The proxy must be loaded by the player. It starts the driver only for an
enabled controller session, after UnityPlayer and GameAssembly load and a
Unity window appears. The driver waits for a usable camera, checks active
XR, and submits leased stereo textures to OpenVR on Unity's render thread.
The controller counts pairs accepted by the compositor. Check the image
and shutdown separately. Players that bypass the local version DLL, pump
messages on a different thread, lack required icalls or use a pipeline
that cannot render through `Camera.Render` may fail to start or render.
The driver targets the Unity 2018.2 through 2023 and Unity 6 ABI families. This
does not establish compatibility with every build or Mono feature parity.

For an offline native build use `scripts/Build-Prototype.ps1 -Il2CppOnly`
after restoring the SDK. With a Release controller build and PowerShell 7
on PATH, run `tests/native/Il2CppPlayerContract.ps1` to exercise startup
and cleanup against a synthetic player without starting a VR runtime.

## Discovery and limits

Discovery uses the executable's parent and only its exact stem plus `_Data`, compared case-insensitively. Other adjacent `_Data` names are reported without selecting them. No drive search, process attachment or recursive tree traversal occurs. Reparse points in selected or discovered paths are refused before descending into them.

The fixed root candidates are `UnityPlayer.dll`, `GameAssembly.dll`, the Mono runtime names under `MonoBleedingEdge/EmbedRuntime`, `Mono/EmbedRuntime` and `Mono`, and these loader locations:

- `winhttp.dll`, `version.dll`, `dxgi.dll`, `d3d11.dll`, `winmm.dll`, `UnityVRRenderBridge.dll` and `doorstop_config.ini`.
- `BepInEx/core/BepInEx.dll`, `BepInEx/core/BepInEx.Preloader.dll`, `BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll` and `BepInEx/config/dev.codex.unityvrinjector.cfg`.
- `MelonLoader/MelonLoader.dll`.
- `BepInEx/core/BepInEx.IL2CPP.dll`, `UnhollowerBaseLib.dll` and
  `UnhollowerRuntimeLib.dll` in that core directory, plus
  `BepInEx/unhollowed/UnityEngine.CoreModule.dll` and
  `Il2Cppmscorlib.dll` under both `BepInEx/unhollowed` and `BepInEx/interop`.
  The native route also checks legacy host PE metadata.
- `BepInEx/interop/UnityEngine.CoreModule.dll` and the fixed dependency candidates `Il2CppInterop.Runtime.dll`, `Il2CppInterop.Common.dll`, `Il2CppInterop.Generator.dll`, `BepInEx.Unity.IL2CPP.dll`, `BepInEx.Core.dll` and `0Harmony.dll` under `BepInEx/core`. These six dependencies, `dotnet/coreclr.dll` and the root `winhttp.dll` are the diagnostic loader comparison set.

Within the selected Data directory, discovery checks `il2cpp_data/Metadata/global-metadata.dat`, Mono runtime names under `Mono`, `Mono/EmbedRuntime` and `MonoBleedingEdge/EmbedRuntime`, then top-level `Managed/*.dll`. For IL2CPP it also checks the native payload, legacy native modules under `BepInEx/plugins/UnityVRInjector`, and UnityOpenXR, openxr_loader and openvr_api DLLs under `Plugins/` and the matching `Plugins/x86/` or `Plugins/x86_64/` directory. It does not inspect serialized scenes or resources. Inventory completeness refers only to this documented set.

The report exposes these fixed bounds:

| Work | Limit |
| --- | --- |
| Artifact attempts, including absent fixed paths | 512 (464 managed DLLs with the standard 48 Mono probes) |
| Entries in each enumerated directory | 1,024 |
| File length | 128 MiB by default, 384 MiB for the root `GameAssembly.dll` |
| Total charged hash and parser reads | 512 MiB |
| Encoded report | 512 KiB |
| Elapsed work checked between I/O calls | 45 seconds, or 120 seconds on Windows UNC shares and mapped network drives |
| PE sections / export names / version blobs | 96 / 16,384 / 4 |
| CLR metadata | 40 MiB for top-level `<game>_Data/Managed` DLLs, 16 MiB for other artifacts |
| CLR metadata string heap | 8 MiB |
| CoreModule type definitions / methods on matching types | 65,536 / 4,096 |

PE offsets, section backing, export ordinals, resource hierarchy, version blocks and metadata shapes are checked before interpretation. An OS read that blocks cannot be interrupted by the elapsed check. Artifact-count or directory-enumeration truncation sets `discovery_complete: false`; conclusions become incomplete-inventory unknowns. The command never treats the retained subset as the whole installation. Output overflow returns a small structured refusal rather than a truncated document.

Exit 0 means the selected executable parsed and bounded discovery finished. Optional malformed or inaccessible artifacts can still make `evidence_complete: false`, with their exact states retained. Exit 2 means invalid arguments, invalid selected executable, failed discovery or a global bound. Neither exit code means that injection works. Resolve inaccessible/refused/conflicting observations and perform separately authorized runtime validation before selecting an adapter.

## Automated checks

Build the normal controller and exercise the public CLI:

```powershell
dotnet build controller/UGEVR.Controller -c Release
python tests/test_inspect_cli.py
```

The fixtures generate data-only PE images and managed assemblies in temporary directories. They cover machine variants, invalid headers/offsets/ordinals/resources, size/count limits, backend decoys and conflicts, engine version disagreement, pipeline and loader evidence, YAML/JSON equivalence, read-only hashes and actual NTFS access-denied paths. Windows junction and ACL checks restore their temporary filesystem state. PyYAML is optional for the development format-equivalence check; shipping has no added dependency. Set `UGEVR_TEST_PWSH` to the PowerShell 7 executable for ACL fixtures when it is not at the bundled runtime path.
