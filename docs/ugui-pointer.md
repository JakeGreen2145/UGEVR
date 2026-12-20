# Synthetic uGUI pointer for a selected game canvas

This #49 adapter is a source opt-in for a controlled Unity 2019.4 Mono host.
It has no registration hook. The injector, headset panel and platform input
modules do not load it. The host supplies all levels and coordinates. No
mouse, keyboard, controller, cursor or VR API is used to produce samples.

## Contract

Compile the pointer adapter and geometry sources listed in
`diagnostics/UguiPointer/Prepare.ps1` or reference their public types.
Construct one `SyntheticUguiPointer` on the Unity main thread
with the current EventSystem and the chosen root canvas GraphicRaycaster.
Use an active Screen Space Camera canvas on display zero with its original
camera restored and no target texture. The selected canvas must own this
interaction surface. Other canvases are never searched for hits. The host
must reserve this synthetic channel and avoid simultaneously feeding the
same action through a game module.

For each capture supply a `PanelHitMap` with the full projected corners
in bottom-left, top-left, top-right, bottom-right order, and the eye width
and height. Supply a continuous bottom-left eye coordinate (add 0.5 to
integer pixel indices for centres). The shared PanelPixels rectangle bounds
the visible whole pixels. Normalization uses the **unclipped** rectangle.
The original camera pixelRect supplies the desktop origin and scale. A
capture clipped on the left therefore still hits the corresponding interior
column. The map assumes the entire original viewport was placed on an
axis-aligned panel. Canted, masked multi-canvas and multi-display
routing and cross-canvas drops are outside the pointer slice.

Call `Sample(selected, map, eyePixel, tracked, focused, pressed, scroll)`
after restoration. Pass the current selection each time. Forward a neutral
sample first. On failed capture pass a null map or call `Cancel()` immediately.
The host must signal loss even if no more samples arrive. Dispose on teardown.
Recreate the pointer after replacing the canvas, camera or viewport.
If the host can replace the ray source or capture session while keeping
the same canvas, use the overload with an opaque reference token after
`selected`. Keep the token stable across map updates from that capture;
use a new token for a replacement and null when ownership is revoked.
The first sample with a replacement token cancels the previous capture
and is consumed. The next valid sample starts with zero movement delta.
While the button is held after cancellation, hover can resume but press,
drag and scroll wait for a valid released sample. Hosts using the original
overload must still signal discontinuities via a null map or `Cancel()`.
The pointer rechecks that the captured leaf, press and drag handlers still
belong to the selected canvas across callbacks. Reparenting to another canvas
cancels capture. Only owed up, end-drag and hover exit cleanup can reach
the surviving original handlers after that move. A new neutral sample is
required to rearm. Scroll follows hover while
drag and release stay with the original handlers. A click requires the same
leaf and click handler through the up callback. This conservative rule can
suppress clicks across two children of the same button. Handlers themselves
can change game state or selection. The adapter never selects a replacement
module, disables an existing module or writes EventSystem selection.

### Cylindrical captures

For a host-rendered vertical cylindrical surface, supply a
`CylindricalPanelHitMap` and call `SampleCurved` with the same stable capture
token. Use tracking meters and a rigid pose at the front midpoint. Local
+X is right, +Y is up and +Z is forward from the viewer; the cylinder axis
is one radius behind the midpoint along −Z. The ray's pose supplies the
origin and its local +Z direction in the same tracking space.

The map accepts only rays starting inside the cylinder. It projects the
forward exit's angle and height onto the original camera's pixelRect.
The left and bottom edges are inclusive; the right and top edges are
exclusive. A miss or switching between flat and curved samples cancels
capture and requires neutral input before another press. The host must
match the actual displayed arc, height and pose. Only unwarped, uncropped
content covering the full arc and height is supported, with an arc of at
most 180 degrees. External rays, occlusion, custom UVs and mixed surfaces
are outside the supported route.

Hosts that need uGUI drop targets can construct the pointer with
`allowDrop: true`. A completed drag sends pointer up to the captured press
handler, one drop to the release target's nearest `IDropHandler` within the
selected canvas, then end drag to the captured drag handler. Drop requires
the same hit and handler after pointer up. Cancellation, an invalidated hit,
or replacement of the target during pointer up permits only owed cleanup.
This dispatches uGUI events. The receiving handler decides what any drop
does, and transfers across canvases remain unsupported.

## Optional keyboard or controller navigation

Construct a separate `SyntheticUguiNavigation` with the current EventSystem,
selected screen-camera canvas and initial Selectable. Reserve navigation,
submit and cancel actions for this host while it owns the channel. Existing
modules remain enabled. The adapter acquires selection only when the
EventSystem has no selection and releases only the object it selected.

Provide the selected canvas, tracking and focus state, and absolute
direction, submit and cancel levels to `Sample`. A valid neutral sample
selects the initial control and arms one action. Explicit uGUI navigation
links route movement only to active, interactable Selectables in the same
canvas. Submits reach the selected object's submit handler. A cancel action
reaches its cancel handler and clears owned selection. Mixed actions and
held levels do not repeat. Focus, capture or selection loss cancels ownership
and requires neutral input before reacquisition. Call `Cancel()` if samples
stop and dispose on teardown. Automatic navigation and wrapping remain
outside the navigation adapter. Hosts can opt into release submission
with `submitOnRelease`. Press captures the owned selection and a clean
release dispatches once. Mixed input, focus or selection loss, and
teardown discard the pending submit. The default dispatches on press.

Buffered feeds can opt into `orderedInput` and use `SampleOrdered` with
positive, consecutive sequence numbers. Older, duplicate and unsequenced
samples leave selection and input state alone. A gap cancels pending
input without releasing owned selection. A valid neutral sample can rearm;
a current focus or canvas loss still releases the selection.

## Optional committed text

Use `SyntheticUguiText` for one explicitly owned, writable legacy uGUI
`InputField` on the selected canvas. Reserve committed text for this channel
while it is active. Only standard single-line fields without validation
callbacks are supported. Leave the EventSystem selection empty and the field
outside native edit mode. The adapter never selects or activates the field,
opens a keyboard, reads global keys or changes an input module.

Pass a stable reference token for the current capture. A neutral sample
with no text or backspace arms one append or backspace. Backspace removes
one Unicode scalar from the end; appends respect the field's character
limit and use its normal text-changed notification. Mixed commands, malformed
Unicode, control characters and line breaks are refused. Call `Cancel()`
when samples stop, and dispose on teardown. Focus, tracking, ownership or
field changes require another neutral sample. Completed edits remain in the
field. Caret movement, selection, composition, clipboard, secure fields
and multiline editing are outside this slice.

For a buffered text feed, opt into `orderedInput` and call `SampleOrdered`
with positive, consecutive sequence numbers for the life of the adapter.
Duplicate or older edits and context reports are ignored. A gap drops prior
neutral, so neither append nor backspace can act until a valid neutral
sample. A current focus or owner change still interrupts the channel.
After neutral, `SampleReplacement` can replace all committed text when the
host's expected value matches the field exactly. An empty replacement clears
it. A stale expected value, invalid text, or no-op consumes the edit without
a change notification. Ordered hosts must include the next sequence number.

## Optional ordered pointer input

A buffered host can opt into `orderedInput` and call `SampleOrdered` or
`SampleCurvedOrdered` with a single positive, consecutive sequence across
both surfaces. Older, duplicate and unsequenced samples are ignored. A gap
cancels the owned press or drag and consumes the gap sample, including any
release or scroll. A later neutral sample is required before another press.
Cleanup sends the owed up, end-drag and exit events without click or drop.
Hover dispatch uses the adapter's own path. Event callbacks may inspect the
public hover data, but editing it cannot add a recipient or remove owed exits.
Scroll pins the handler before callbacks and rechecks the authored pointer
position, hit and handler afterward. A changed hit or handler drops the
event, and a stable target receives the original scroll delta.
A new press also pins its down, press and drag recipients before hover.
A changed recipient before down cancels the press. After down, drag
initialization requires the live raycast to still hit the same leaf and
handler. Cancellation still sends the owed up.

## Offline replay

From the repository root in Windows PowerShell:

```powershell
dotnet run --project tests/UguiPointer -c Release
python -m unittest discover -s diagnostics/UguiPointer
& ./diagnostics/UguiPointer/Prepare.ps1
```

The .NET checks use the real mapping and dispatch code with chosen raycast
leaves. Python negative controls exercise the trace reader. Prepare compiles
against installed Unity and uGUI references and stages a unique local
project. None of these steps establishes actual Unity handler delivery.

The first Null player attempt at `0e029af` remains failed. The retained
trace (SHA256 `f2c2b134aef3a50f59780b2b0f90fde0874d94379fea907efcd7868f2e67785a`)
had no current event camera on A exit and omitted R enter and exit. It
cannot establish why R missed. Both graphics now participate in the initial
canvas layout. The up handler swaps their raycast eligibility. Independent
game raycasts require A alone before the press and R alone after release
at the original screen coordinate (240, 180). The required event sequence
and trace reader are unchanged.

## Exclusive validation runbook

One separately authorized validator sequence on the primary Windows desktop.
Allow 240 seconds for planning. Use the reviewed clean SHA, Unity 2019.4.31f1
with Windows Mono support and built-in com.unity.ugui 1.0.0. Use a clean
shell without injection or VR overrides. No SteamVR, hardware graphics, game
installation, physical input or OS input automation. Stop on the first failure
and retain the project, logs, exit codes, elapsed times and any partial trace.

```powershell
$ErrorActionPreference = 'Stop'
$editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
$project = & ./diagnostics/UguiPointer/Prepare.ps1 -Editor $editor
$build = Start-Process -FilePath $editor -WindowStyle Hidden -PassThru -WorkingDirectory $project -ArgumentList @(
    '-batchmode','-nographics','-quit','-projectPath',('"' + $project + '"'),
    '-executeMethod','BuildPointerGame.Build','-logFile',('"' + $project + '\editor.log"'))
if (!$build.WaitForExit(180000) -or $build.ExitCode) { throw 'Fixture build incomplete' }
$exe = Join-Path $project 'Player\Pointer.exe'
$player = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru -WorkingDirectory "$project\Player" -ArgumentList @(
    '-batchmode','-nographics','-screen-width','800','-screen-height','600','-screen-fullscreen','0',
    '-logFile',('"' + $project + '\player.log"'))
if (!$player.WaitForExit(45000) -or $player.ExitCode) { throw 'Fixture player incomplete' }
python ./diagnostics/UguiPointer/verify.py "$project\Player\events.txt"
if ($LASTEXITCODE) { throw 'Unexpected game trace' }
Get-FileHash -LiteralPath "$project\inputs.json","$project\editor.log","$project\player.log",$exe,
    "$project\Player\Pointer_Data\Managed\Assembly-CSharp.dll","$project\Player\events.txt"
```

Require both owned processes exited, no exceptions or input errors in logs,
a clean checkout and a fresh trace with exactly 151 handler records plus
the original active module advancing another frame with selection intact.
The game observer records cell, event, pointer ID, screen and canvas-local
positions, event cameras, press origin, movement and scroll. The reader
checks two differently scaled grids, clipped edges, drag across cells,
release, scroll, tracking/focus/selection/capture loss during press and drag,
replacement during up, held recovery and disposal. Record cleanup separately.
Timeout is a stop and escalation condition. A pass applies only to this
controlled scene and synthetic channel.

## Headless trace refusal

The single queued attempt at `0e029afb52e0ea74d89e98ba9b6d9a415b5b9266` built in 27.576 seconds and ran the Null graphics player in 4.693 seconds. Both processes exited zero. The exact verifier refused 150 trace lines where it required 151 handler records plus a module receipt. Comparing scenario, target and event keys against the expected sequence identifies two missing replacement-target records, `replace R enter` and `replace R exit`. The trace ends with `preserved 2 3`. The length refusal prevented full field validation.

Postflight confirmed the exact clean checkout and zero remaining owned processes. The disposable project and partial trace were retained. The queue recorded a failed attempt and released the lease.

Evidence retained under `build/ugui-pointer-c0d9c7ce1afe4e218a492203bb0c899c` in the runtime checkout.

| Artifact | SHA-256 |
| --- | --- |
| Player/events.txt | `f2c2b134aef3a50f59780b2b0f90fde0874d94379fea907efcd7868f2e67785a` |
| replay-refusal.json | `847dbd948020280a06d961145bd0958488d3bfdb23ba0e718383edbd314c8859` |
| cleanup.json | `e10d10c5abb7bc1605791a0579abdefc146a453cfe124cc7d1523752d283b9b9` |
| queue-receipt.json | `87483a97afb9558def4e43e4ee4563c879616cf1977ba5eb756ec166188770f1` |

## Corrected headless trace pass

The single queued attempt at `6ce43ede4fc5a8b2f936319f9f507ab78e02ba7e` passed all 151 handler checks and retained the `preserved 2 3` module receipt. Both replacement-target events, `replace R enter` and `replace R exit`, were observed. The editor exited zero in 22.829 seconds and the Null graphics player exited zero in 3.943 seconds. The earlier `0e029af` trace refusal remains a separate result.

Postflight confirmed the exact clean checkout and zero remaining owned processes. The disposable project was retained and the passing queue result released the lease. Scope is the authored synthetic uGUI scene.

Evidence retained at `X:\ugui-pointer-6ce43ed`.

| Artifact | SHA-256 |
| --- | --- |
| editor-exit.json | `248790e80e936a38c8f9682edf0239f9c4b9c7a26f2fbabdaa840f7c88d44d10` |
| player-exit.json | `871de784b9bce61750f8e50a86cd6fbede264d99a7c99541ff881e840d8c5c0c` |
| Project/Player/events.txt | `4dd10394ef1dc5c4c040c076870c769be9555d43f50d80090f4b1e7f426d12e7` |
| replay.txt | `711cadd1ae20cc036ef5e59c495b185c6368ddc53637cc97106c3c92ee4e0e87` |
| cleanup.json | `e1ab6251445d5c02530ce034ba23855d5b8e9a2721f58480d4e505bfdae4d63a` |
| queue-receipt.json | `597625e0316d954281076a4bac1db7ba365bb2485858778b6d20fba782161525` |

### Proposed graphical closeout

Use the existing disposable `Prepare.ps1` and Unity 2019.4.31f1
`BuildPointerGame.BuildVisible` entry. The editor argv is
`-batchmode -quit -force-d3d11 -buildTarget Win64 -projectPath <project> -executeMethod BuildPointerGame.BuildVisible -logFile <editor-log>`.
The separate player argv is
`-force-d3d11 -screen-fullscreen 0 -screen-width 800 -screen-height 600 -ugevr-visible-pointer -logFile <player-log>`.

The prior graphical attempt reported 3824×984 although its argv requested
800×600. Unity 2019.4 documents standalone player batch mode as headless.
This separate non-batch build identifies itself as UGEVR Visible uGUI Fixture
and uses fixed 800×600 windowed defaults. The only input module is the authored
SentinelModule. If the private window has the wrong client extent, the fixture
requests 800×600 in windowed mode once and allows up to eight frames to settle.
Entry and capture require the exact window mode and dimensions. No display mode
or global Windows setting is changed. The ordinary headless Build entry and
launch arguments remain separate.

See the Unity 2019.4 [standalone command line](https://docs.unity3d.com/2019.4/Documentation/Manual/PlayerCommandLineArguments.html),
[PlayerSettings](https://docs.unity3d.com/2019.4/Documentation/ScriptReference/PlayerSettings.html)
and [Screen.SetResolution](https://docs.unity3d.com/2019.4/Documentation/ScriptReference/Screen.SetResolution.html)
contracts.
Use fresh private output and exact tool pins. Proposed root deadlines are 60 s
for staging, 600 s for the editor, 90 s for the player and 30 s for replay.
Use the existing reviewed containment boundary and require a natural zero
exit and clean scope for every phase. Exact drain allowances require review.

Run `python -B diagnostics/UguiPointer/verify.py <private-Player>/events.txt --visible`
for the graphical evidence. It replays the original handler trace, then
checks RGB24 neighborhoods at the actual down and scroll coordinates against
the separately authored selected-canvas colors. It also requires the text
and peer observer receipt. The fixture checks committed text on one legacy
field after pointer teardown, refusal during focus loss and held recovery,
then a fresh neutral and scalar deletion. The peer positive control proves
the fixture's cooperative reservation boundary only. The ordinary headless
argv and trace-only replay remain available without the visible flag.

The graphical branch still requires qualification. The existing catalog
covers the pointer trace and replay controls as repository work and has no
graphical uGUI slot. IMGUI private draw and fault restoration are separate
evidence. This fixture does not establish stock game OnGUI extraction, native
keyboard input or game-wide input suppression.
