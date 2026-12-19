# D3D12 registry presence diagnostic (#44)

The Hub editor and private AOT editor inspected on this desktop both
reported 2019.4.31f1_bd5abf232a62. Both shipped the same PluginAPI
IUnityGraphicsD3D12.h with SHA256
585E123386A0F1C238911CC7013D8091059DDC1D1E0C3D0683D1BB9F20B888D4.
The highest declared interface was v5. Neither installation establishes
the [production v7 contract](../../docs/unity-d3d12-adapter.md).

* v5 declares GetCommandQueue and ExecuteCommandList with expected and
  post-execution states. It lacks ConfigureEvent for queue access, flush
  and worker synchronization. A returned pointer alone cannot authorize
  direct queue execution.
* State declarations are inputs. The legacy unversioned state functions
  give no proof here of the actual state of every eye subresource, producer
  completion, cross-queue ordering or coherent restoration. Keep the
  [transfer prerequisites](../../docs/d3d12-transfer.md) in force.
* Header declarations alone leave runtime registration unknown. Presence
  of the exact v7 GUID still leaves the device, queue ownership, state
  transitions, barriers, callback quiescence and compositor release open.

## Offline preparation

Use a fresh writable local path. The script refuses an existing root and
unknown editor headers. It stages the project and runs the desktop fixture
and compiler checks only.

~~~powershell
$root = Join-Path $env:TEMP ("registry-" + [guid]::NewGuid().ToString("N"))
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityD3D12/Prepare.ps1 -Root $root
~~~

Registry.cpp uses the installed IUnityInterface and IUnityGraphics.
The three versioned identifiers were checked against the
[pinned Unity header](https://github.com/Unity-Technologies/NativeRenderingPlugin/blob/522254181faf188efa8b50c3e3bf6fce720b26e4/PluginSource/source/Unity/IUnityGraphicsD3D12.h)
with the hash in Registry.cpp. The fixture supplies all eight presence
masks with deliberately unusable interface pointers. It checks an absent
registry lookup, unavailable renderer getter, wrong renderer and unload.
The probe reads GetRenderer and tests the registry results for null. It
never calls a D3D12 table, reserves events, requests a device or queue,
creates eye textures, submits commands or starts a VR runtime.

## Controlled observation boundary

The dedicated editor entry point is BuildRegistry.Build. It targets
Windows x64 Mono and D3D12 only. A separately authorized player observation
would need matching preflight inputs, built plugin hash, editor and player
logs, process exit and exactly one UGEVR_REGISTRY line for that version
and renderer. Exit zero means the observation succeeded. A v7=0 result
refuses the production adapter. A v7=1 result permits further investigation
only. Negative masks identify unload or missing initialization (-1),
missing registry (-2), missing graphics interface or getter (-3), and
renderer mismatch (-4). Leave production startup and package selection
unchanged. Never cast an earlier interface to v7.
