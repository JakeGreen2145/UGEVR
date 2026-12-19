# Approved Lua action reader

Run the independent [controlled consumer](../examples/lua-actions/Program.cs)
in a VS 2019 x64 Native Tools prompt with the [pinned Lua source](Offline.md),
.NET 3.5 reference assemblies and the .NET 10 SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File sdk/examples/lua-actions/run.ps1
```

The runner builds the separate action adapter with `sdk/lua/build.ps1 -Actions`,
runs the native pose and local action checks, then exercises the Lua consumer
on both managed targets. `-ManagedOnly` on the runner checks registration
refusals without native compilation or Lua execution. The normal example
requires `--approved-example` and checks separate source pins for [trigger.lua](trigger.lua),
[adjusted-trigger.lua](adjusted-trigger.lua) and [trigger-travel.lua](trigger-travel.lua).
The plain trigger sequence reports 0, 0.75, 0.75, 0
across neutral admission, two samples and neutral cancellation.

## Trust and lifetime

Compile [LuaActions.cs](LuaActions.cs) and [LuaSettings.cs](LuaSettings.cs)
alongside the [local bridge](../local/README.md).
Bind the cooperating player explicitly before admission. Use the same private
publisher bindings as the [controlled host](../examples/local-actions/host.cpp).
Keep the Lua DLL and callback code loaded through successful disable.

```csharp
LuaActions active;
string error;
var status = LuaActions.TriggerTrusted(input, player, origin,
    BeginLocal, EndLocal, PublishLocal, profile, file, reviewedBytes,
    approvedActionSha256, runIfCurrent, Report, out active, out error);
```

- Require a distinct operator decision for action access. The trusted host
  chooses the binding, profile, script and exact action-approved SHA-256.
  Never derive the approval from incoming bytes or from an existing pose grant.
  The adapter clones and hashes the selected bytes before native registration.
  Labels identify errors and never resolve files.
- Supply a trusted guard that verifies that same approval and selected source,
  then executes its delegate once synchronously on the owner under the selection
  lease. The guard covers the initial chunk and every action including cancellation.
  The example uses a revocable in-memory grant. A package consumer can use
  [Receipt.RunIfCurrent](../../controller/UGEVR.Controller/LuaPackageHandoff.cs)
  after ConsumeTracked returns, alongside independent action approval. Do not
  reenter the package lease, queue the delegate or perform package operations in
  the report. The controller guard involves disk I/O.
- Unbinding, handoff or explicit disable delivers one neutral cancellation for
  the last successfully mirrored event while approved. A revoked selection
  skips all further script execution, even cancellation. Clear host-side held
  state on refusal, disable and failure. Revocation is checked at the next
  guarded operation. There is no background watcher.
- Always retain any returned registration, including after a failed stop.
  Call `Disable()` on the owner outside dispatch, including when unbound
  before admission. Retry a busy stop after the callback returns. Repeated
  successful disable is harmless. New registration needs a new binding and
  approval. This releases script state without unloading the module.
- `Error` identifies the script and failure. `LastCallbackTicks` measures the
  Lua invocation in Stopwatch ticks. A failed callback detaches observation
  without refusing the player's accepted input. Only trusted host reporting
  code sees the finite numeric result.

## Opt into a read-only settings snapshot

Use `TriggerWithSettings` only when the operator has granted the approved
script access to settings for this profile. Pass the existing trusted local
settings directory. A record on disk never authorizes script execution.

```csharp
LuaActions active;
string error;
var status = LuaActions.TriggerWithSettings(input, player, origin,
    BeginLocal, EndLocal, PublishLocal, "demo", "adjusted-trigger.lua",
    reviewedBytes, approvedActionSha256, settingsDirectory,
    runIfCurrent, Report, out active, out error);
```

This reads the [existing settings store](Settings.md) under the selection
guard after reserving the binding and before loading Lua. The exact
case-sensitive profile, basename and approved source digest must match.
A missing record supplies defaults without writing. A mismatched, malformed
or aliased record refuses activation. Ordinary `TriggerTrusted` skips the store
and supplies only the action reader.

The second argument is a fresh read-only view on every callback, including
cancellation. It exposes the boolean `invert` and integers `gain_percent` and
`offset_mm` with the same bounds and defaults as pose settings. Field writes
fail the callback and detach observation. Only values enter Lua. The action
adapter has no save operation. Changes by the settings owner take effect on
the next approved reload, which retains the directory and requires the
original source digest even if the file is absent. A changed script needs
a separate activation with its own reviewed settings selection.

The [independent checks](../examples/lua-actions/SettingsChecks.cs) use a
private fixture directory and the existing owner save operation. With the
adjusted trigger, a sample of 0.75 reports 0.75 by default and -1.5 after
reloading with inversion and a gain of 200 percent. This value is for display.

### Worked example with reload and revocation

[trigger-travel.lua](trigger-travel.lua) displays a position on a virtual
100 mm slider. The [controlled host](../examples/lua-actions/TravelExample.cs)
uses a private settings directory and offers the same quarter press twice.

| Host operation | Display | What Lua sees |
| --- | --- | --- |
| Save inversion, 200% gain and a 10 mm offset while active | 25 mm | The original defaults still apply |
| Reload the same approved bytes | 0 mm | The old callback receives cancellation, then the new one receives neutral admission |
| Offer the quarter press again | −40 mm | The new offset minus twice the 25 mm travel |
| Revoke approval, then offer another sample | Cleared | No callback, including cancellation |
| Restore approval without registering again | Cleared | The retired script stays detached |

The host clears the live display when observation closes. The last reported
number remains in test history only. Revocation leaves the settings record
and the player's gameplay binding intact.

## Replace an active script

Call `ReloadTrusted` on the idle owner with a strictly newer binding ID,
a trusted host operation that prepares a fresh OpenXR binding for the same
player, and the replacement's independently approved bytes and selection guard.
The registration keeps its original host, profile, file label and report sink.
Keep the old registration available during cancellation. Use a separate output
variable for the candidate.

```csharp
LuaActions next;
string reason;
var status = active.ReloadTrusted(nextBindingId, PrepareLocalBinding,
    reviewedBytes, approvedActionSha256, runIfCurrent, out next, out reason);
if (status == ActionStatus.Ok) active = next;
```

The [controlled replacement checks](../examples/lua-actions/ReloadChecks.cs)
explicitly unbind and bind their own synthetic player in `Rebind`. Only use
this approach when the player owner permits that change. The preparation runs
under the new selection guard and must not reenter package operations. An
already admitted binding cannot be reused. No script can initiate a rebind.

- Wrong thread, reentry, a retired registration or an invalid binding ID
  refuses the request before changing the current subscription.
- After those checks the old script stops first. Only an approved old
  registration can process its final cancellation. A failed cancellation or
  unconfirmed host stop blocks the candidate. Retain the old handle and retry
  `Disable()` if cleanup was refused.
- A digest mismatch, withdrawn approval, failed binding or Lua load error
  leaves the old script stopped. Keep any non-null failed candidate for
  `Disable()` as well. No rollback or automatic retry occurs.
- Successful replacement starts with a new Lua state and neutral admission
  even for identical bytes. Saved guard operations expire on return. A stale
  handle cannot reload or stop its successor.

## Lua contract

Return one function taking a reader. Use `read("event")` to distinguish
`admitted`, `sample` and `cancelled`. Read one field per call. A saved reader
expires on return, even if cancellation uses the same frame number. Copied
scalars are historical. Cancellation is separate from button release.

| Fields | Values |
| --- | --- |
| source, profile | openxr and touch or index |
| binding, generation, frame, epoch | Unsigned decimal strings without precision loss |
| display_time | Signed integer predicted XrTime |
| move_x, move_y, look_x, look_y | Normalized axes from -1 to 1 |
| trigger | 0 to 1 |
| west, south, east, start | Boolean levels |

The shared Lua 5.4.8 executor accepts text up to 16 KiB, limits its allocator
to 256 KiB and applies a 10,000-instruction hook per chunk and callback.
It opens no standard libraries. There are no device, feedback, settings write, pose,
file or host mutation functions. A script error, unknown field, expired read
or nonfinite result ends delivery. These limits do not sandbox untrusted code
or enforce a wall-clock deadline. Only synthetic desktop delivery is tested.
No Unity player, package activation, runtime input or device is started.

## Host settings panel

In a trusted editor between frames, call
`registration.EditSettings(new SettingsPanel(Console.In, Console.Out).Draw, out error)`
on the owner thread of a settings-enabled registration. The example
[text panel](../examples/lua-actions/SettingsPanel.cs) shows the profile and
file, offers an invert toggle, integer gain and millimetre offset, and requires
an explicit `save`. Dismissal returns null and leaves storage untouched.
Keep blocking console input outside any frame loop.

The host checks approval before displaying values and again before saving.
The existing store refuses conflicting file changes. Lua keeps its activation
snapshot and receives no editor or file API. Reload or reopen with the same
approved source to see changes. The disposable example reopens a 200% inverted
gain, checks that 0.75 becomes −1.5, then revokes approval during an edit
and verifies the record remains unchanged and delivery stops.
