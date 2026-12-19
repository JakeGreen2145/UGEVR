# OpenXR binding profiles

`OpenXRBindingStore` resolves the bindings offered to OpenXR before action
attachment. It uses the controller's `ProfileStore` root and game identity.
The API does not discover a game, edit runtime settings or change an active
session. The packaged action host uses built-in choices unless the launch
explicitly forwards a resolved selection.

## Edit bindings offline

Use `UGEVR openxr-bindings --help` to list the supported choices. These
PowerShell 7 examples use a disposable profile root and a Release build. For existing settings
point `--storage-root` at the same root used by the controller's profile
commands and supply the selected game's ID.

~~~powershell
$root = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
$touch = @('--storage-root',$root,'--game-id','steam:1001','--profile','touch')
./scripts/UGEVR.ps1 openxr-bindings show @touch --scope personal
./scripts/UGEVR.ps1 openxr-bindings set @touch --scope global --hand left --primary y/click --swap-trigger-squeeze true
./scripts/UGEVR.ps1 openxr-bindings set @touch --scope personal --hand right --primary b/click --swap-trigger-squeeze false
./scripts/UGEVR.ps1 openxr-bindings show @touch --scope personal
./scripts/UGEVR.ps1 openxr-bindings reset-hand @touch --scope personal --hand right
./scripts/UGEVR.ps1 openxr-bindings remove @touch --scope personal
./scripts/UGEVR.ps1 openxr-bindings show @touch --scope personal
~~~

Use `--profile index` for Valve Index. Each `set` replaces one hand's two
choices and preserves the other hand. `show` reports both hands, their
combined flags and the winning source at the requested scope. Personal
lookup includes inherited values. Global lookup ignores personal files,
and **global edits affect every game without its own override**.

In the example, the second personal lookup reports `source: "personal"`
and `native_flags: "7"`. Resetting the right hand keeps the personal file.
Removing it restores global inheritance, so the last lookup reports
`source: "global"` and `native_flags: "5"`. Removing at global scope
instead returns the global profile to factory defaults. An absent file
returns `removed: "false"`. Invalid options or an invalid selected file
return exit code 2. These commands never start a player or apply edits
to a running session.

## Edit through the controller API

Supply a profile store for the selected game. This example edits the global
Touch left hand, then changes the right hand for this game alone.

~~~csharp
var bindings = new OpenXRBindingStore(store);
bindings.Save(OpenXRProfile.Touch, OpenXRBindingScope.Global,
    OpenXRHand.Left, new OpenXRHandBindings("y/click"));
bindings.Save(OpenXRProfile.Touch, OpenXRBindingScope.Personal,
    OpenXRHand.Right, new OpenXRHandBindings("b/click", SwapTriggerAndSqueeze: true));
var touch = bindings.Resolve(OpenXRProfile.Touch);
var index = bindings.Resolve(OpenXRProfile.Index);
~~~

| Interaction profile | Left primary | Right primary |
| --- | --- | --- |
| Oculus Touch | X or Y | A or B |
| Valve Index | A or B | A or B |

The first choice in each cell is the default. Use the lowercase component
name followed by `/click`. Swapping trigger and squeeze exchanges both
analog inputs on that hand, including their effect on the existing mapper.
Stick, aim and grip retain their own paths. These choices do not edit
[game-side controls](openxr-local-player.md).

Each profile resolves separately. A personal file wins as a whole over the
global file. Without either file the built-in profile wins. The first
personal edit copies the other hand from the effective profile. Later
global edits cannot change that snapshot. Inspect `Source` on the result.

* `ResetHand(profile, scope, hand)` saves factory values for just that hand.
* `Reset(profile, OpenXRBindingScope.Personal)` removes that game's profile
  file and restores inheritance from the current global choices.
* `Reset(profile, OpenXRBindingScope.Global)` removes the global file.
  Other games' personal files remain in force.

## File contract and restart

The [pinned UEVR binding loader and writer](https://github.com/praydog/UEVR/blob/4ee5c6b6162dee2291fc75f9dfc57667f6d45a2d/src/mods/vr/runtimes/OpenXR.cpp)
define the profile filename, JSON binding rows and game-first lookup.
Under the UGEVR profile root, use `global/openxr/` or
`games/<game digest>/personal/openxr/`. The files are
`_interaction_profiles_oculus_touch_controller.json` and
`_interaction_profiles_valve_index_controller.json`.

The supported subset is one `bindings` array with twelve `action` and
`path` string pairs. Each hand supplies `stick`, `trigger`, `squeeze`,
`primary`, `aim` and `grip`. Paths are absolute OpenXR input paths, for
example `/user/hand/left/input/x/click`. Action names are UGEVR's. Extra
fields, vector associations, unknown actions, duplicate rows, incomplete
swaps and unsupported paths are refused. An invalid selected file blocks
resolution, save and reset. Repair it explicitly before retrying.

## Forward a selection to a cooperating player

Only the private scripted Mono D3D11 paired-action route supports this
handoff. Use matching controller, injector and host versions. For a fresh
launch, a trusted caller adds one argument to the existing explicit
`-ugevrOpenXR` and `-ugevrPairedActions` launch. Use the game selected by
the caller independently of the store.

~~~csharp
startInfo.ArgumentList.Add(bindings.CreateLaunchArgument(selectedGameId));
~~~

The caller must separately provision the player's BepInEx
`[Input] OpenXRBindingGameId` with its canonical `steam:` or `assigned:`
identity. The default is empty. This checks agreement between cooperating
launch and installation settings. It does not authenticate the executable
or protect against someone who can edit the arguments or configuration.
Do not copy an old argument into a persistent shortcut.

For example, `-ugevrActionBindings=v1/steam:1001/5/a` selects Touch left Y
and Index right B, each with trigger and squeeze exchanged. The controller
locks both profiles while resolving them. The player requires one lowercase
hex digit per profile and rejects duplicates, mismatched IDs and malformed
selections before host attachment. No selection leaves the original
enable call intact and does not read the extra setting.

The host stores both masks under its creation lock and supplies
`ActionBindings{touchFlags, indexFlags}` to the `Actions` constructor.
Bits 0 and 1 select alternate left and right clicks. Bits 2 and 3 exchange
left and right scalar pairs respectively. All other bits are invalid.
Session replacement reuses the launch snapshot after closing the previous
route. Profile edits, override removal and reset take effect on a fresh
launch with a newly resolved argument. A change notification from the
player's game ID setting revokes the selection even if restored. The next
owner or delivery check stops the route and cancels held input. Recovery
cannot re-enable it. Restart the player to opt in again. The injector does
not poll files or change bindings on an attached session.

Run `scripts/Test-OpenXRActions.ps1` for disposable storage, fresh test
processes and a scripted dispatcher that captures all 24 suggested paths.
The tests also check second-game isolation, reset and malformed files.
`scripts/Test-OpenXRActionHost.ps1` passes the controller's generated
argument to a managed fixture with a scripted loader and CPU WARP. Its
independent path table checks the example above, including replacement
with a fresh host token and cancellation on revocation. The standard
recording fixture still expects defaults.

The separate [binding player run](https://github.com/JakeGreen2145/UGEVR/pull/440)
used the packaged controller and a disposable profile for `steam:1001`.
The private loader recorded all 24 expected suggestions. That run predates
the command-line editor. It covers the paths offered to the scripted loader.
Selection by an external runtime and in-session rebinding remain unverified.
