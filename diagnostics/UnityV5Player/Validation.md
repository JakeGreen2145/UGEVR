# Controlled v5 player validation (#44)

This standalone diagnostic asks whether one Windows x64 Mono Built-in player on
2019.4.31f1 can deliver a stereo command list through the v5 worker and expose
the correct pixels after the original frame fence completes. No Unity command
queue is requested. There is no VR loader, session, injection or production
activation. The observation step runs a real editor and D3D12 player.

## Offline preparation

From the repository root in Windows PowerShell, use Python 3.11+ and a new
local directory. Keep the preflight hash separately with the checkout SHA.
The optional CheckWarp switch exercises the freshly built DLL in nine bounded
CPU WARP processes. It never opens Unity.

~~~powershell
$probe = 'diagnostics\UnityV5Player'
$editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
$root = Join-Path $env:TEMP ('v5-player-' + [guid]::NewGuid().ToString('N'))
python -B "$probe\test_observe.py"
if ($LASTEXITCODE) { throw 'Receipt tests failed' }
powershell -NoProfile -ExecutionPolicy Bypass -File "$probe\Prepare.ps1" -Root $root -Editor $editor -CheckWarp
if ($LASTEXITCODE) { throw 'Preflight failed' }
$sha = (Get-FileHash -LiteralPath "$root\preflight.json").Hash
~~~

The script pins the editor revision and three PluginAPI headers, compiles the
guarded plugin and checks the managed references. The WARP cases exercise
successful handoff, wrong eye bytes, reset, an invalid returned fence, a copy
on another thread, cancellation before and during bootstrap, an undrained
copy and a wrong-thread marker. The scripts leave this directory intact.

## Authorized validation worker only

Use the trusted fresh project and the same checkout as preparation. Run once.
Stop on any refusal and retain the entire directory, including partial logs and
exit records. Do not edit or reuse a failed project. The editor limit is 240 s
and the player limit is 60 s. The player uses the actual D3D12 adapter.

~~~powershell
python -B "$probe\observe.py" observe $root --editor $editor --preflight-sha256 $sha
if ($LASTEXITCODE) { throw "Preserve refused observation at $root" }
~~~

Replay a completed observation offline at the original path using the saved
hash. Both launch and replay require exactly one case-insensitive match for
the plugin basename in the whole player, at
`UnityV5PlayerProbe_Data/Plugins/x86_64/UgevrV5Player.dll`. Preserve the
editor and player requests, logs and exits, preflight,
build inventory and run receipt. Hashes detect drift against trusted inputs.
They do not authenticate the machine or replace review of both logs.

~~~powershell
python -B "$probe\observe.py" replay $root --preflight-sha256 $sha
~~~

## Reading evidence

* The DLL pins itself for this disposable process. Load captures the registry.
  A render event initializes the ordinary v5 producer. The copy callback must
  run once on that same thread before it can submit. The probe rejects thread
  changes conservatively. A matching ID alone cannot prove API permission.
* Two distinct 13 by 7 linear RGBA8 render textures receive opaque red and
  green clears in the same command buffer as the single ticket event. Keep
  their Unity objects alive and unchanged. Descriptor fields are width by
  height, DXGI format (27 typeless or 28 UNORM) and flags (1 render target).
* Poll once per update for at most 120 updates or five seconds including
  bootstrap. The captured pre-submit value must be below the returned value.
  The original fence must reach that value without the removal sentinel.
  Only Ready (take=3) and the original generation allow readback. A private
  DIRECT queue copies both outputs to CPU buffers. Its own fence must reach
  one before mapping. Both eyes must match all 91 RGBA pixels.
* Seal scheduling and allow up to 30 updates or two seconds for a trailing
  render event. Only a marker on the completed bootstrap thread can drain
  the producer and unregister notifications. It unregisters even if GPU work
  remains uncertain. A missing or wrong-thread marker leaves the registration
  intact. The unload export never tries to unregister on Unity's behalf. Release
  Unity textures only on success. On ambiguous work keep leases through
  process exit. The player records the first refusal with the evidence fields.
  Copy errors -1/-2/-3 indicate private fence or device, map or pixel failure.
  -4/-5/-6/-7/-8 indicate invalid poll, producer refusal, identity mismatch,
  private setup or submission failure, or generation change respectively.
* A pass requires the pinned player inventory, zero exits and one matching
  UGEVR_V5 log line. Inspect any graphics warnings. This checks a single copy
  and callback sequence. It does not establish all resource transitions,
  callback quiescence, unload safety, reuse, reset or loss in a real player,
  frame progress during an open XR prediction, or any VR compatibility cell.
