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
requires `--approved-example` and only accepts the reviewed [trigger.lua](trigger.lua)
bytes. Its accepted sequence reports 0, 0.75, 0.75, 0 across neutral admission,
two samples and neutral cancellation.

## Trust and lifetime

Compile [LuaActions.cs](LuaActions.cs) alongside the [local bridge](../local/README.md).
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
It opens no standard libraries. There are no device, feedback, setting, pose,
file or host mutation functions. A script error, unknown field, expired read
or nonfinite result ends delivery. These limits do not sandbox untrusted code
or enforce a wall-clock deadline. Only synthetic desktop delivery is tested.
No Unity player, package activation, runtime input or device is started.
