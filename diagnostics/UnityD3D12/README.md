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

## Registry lifetime

A new load hides the previous mask immediately. Only the current inspection
can publish its result. The scripted host interrupts the graphics lookup,
renderer query and each of the three GUID lookups. An unload leaves the
probe unavailable, a reload preserves the replacement v7-only mask, and
an invalid replacement preserves its refusal. The interrupted inspection
makes no further calls after observing the change.

The host must keep the registry and module alive through outstanding calls.
These inline callback tests cannot establish concurrent host quiescence
or grant queue access.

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

## Controlled observation on 2019.4.31f1

One Windows x64 Mono player on the Hub editor produced mask 1. The engine
reported Direct3D 12 at feature level 12.1 on an NVIDIA GeForce RTX 3080.
The registry returned v5 only. Both v6 and v7 were absent. Editor and player
exited zero. This rules out the current v7 route on this exact player.
No queue, resource state or VR runtime was accessed by the diagnostic.

| Artifact | SHA256 |
| --- | --- |
| Preflight | 8709043a15fea4e9de3826282333838f02db686dadb38302b530f7b832a56dd1 |
| UgevrRegistry.dll | d5f7834484176210f3a68c7a0951c4fc75968f7885302f23200b1d58254ad64b |
| Build manifest | 9ec15abb65d6d557b08b170145a99c1c3b9242cefa42bea399e14685479590a7 |
| Editor log | 943ffa3f331db51599c974371656c7beee6f30ff9f671e86b8ef9b7d5490927f |
| Player log | 0678db190f145fc14845e30d3ab50ca2941546dddd4d8d063bc5de6230b1c3c6 |

Run the following offline against the retained project. The replay checks
request arguments, exits, logs, player inventory and the plugin against
the preflight hash. Keep the original project path for argument identity.

~~~powershell
python -B diagnostics/UnityD3D12/test_observe.py
python -B diagnostics/UnityD3D12/observe.py replay $root
~~~

The separate observe action consumes a trusted new preflight root plus
--editor and --preflight-sha256. It launches a single editor build followed
by one player only after inventory validation. Keep the original receipts
on any failure. The reader never treats a successful observation as D3D12
submission support.
