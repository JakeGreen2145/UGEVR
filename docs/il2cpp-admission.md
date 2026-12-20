# Offline IL2CPP capability inspection

Use a local, stationary copy of a Windows build you control. The [controller inspector](installed-player-inspection.md) reports `engine_adapter.il2_cpp.interop_methods` for 21 selected camera, pose, rendering, scheduling and scene signatures. The optional Python command adds generated C++ observations to those rows. Neither command starts a player, loads inspected assemblies, generates wrappers or installs a loader. Generic IL2CPP launch stays refused.

## Collect a report

For a separate comparison of shipped assembly and startup declarations, see
[renderer candidate selection](il2cpp-renderer-candidates.md). Those files
do not supply wrapper or native body evidence.

Run from the repository on Windows x64 with the .NET 10 SDK and Python 3.11 or later. Keep the destination outside the inspected folders. Use the executable in the prepared copy with its existing BepInEx files and generated `BepInEx/interop/UnityEngine.CoreModule.dll`. Missing dependencies remain visible. Do not run a player to fill gaps.

```powershell
dotnet build controller/UGEVR.Controller -c Release
$exe = 'X:\Example\Hosted\Example.exe'
$original = 'X:\Example\Player'
scripts/UGEVR.ps1 inspect --game-exe $exe --format json
python -I scripts/inspect_il2cpp.py --game-exe $exe --player $original > report.json
if ($LASTEXITCODE -ne 0) { throw 'Inspection failed' }
$report = Get-Content -Raw report.json | ConvertFrom-Json
$report.engine_adapter.il2_cpp.offline_evidence.source_reader
$report.engine_adapter.il2_cpp.interop_methods | Format-Table body, generated_cpp, observation, signature -Wrap
```

## Compare retained reports

Use two complete JSON reports saved by this Python inspector. This mode
reads only the two supplied local files. It never starts the controller,
opens recorded paths or requires access to the installation.

~~~powershell
python -I -B scripts/inspect_il2cpp.py --compare-reports C:\Evidence\original.json C:\Evidence\prepared.json
if ($LASTEXITCODE -ne 0) { throw 'Report comparison refused' }
~~~

Each report must be a regular, unlinked file of at most 1 MiB. The reader
checks each report's recorded identity digest, then matches the length
and SHA-256 of the executable, UnityPlayer, GameAssembly and metadata by
role. The aggregate digest can change when a wrapper or generated source
is added. Comparing only that digest would reject the very change under
investigation.

The summary includes both file digests, wrapper hashes, body counts and
transitions across 42 distinct signatures. A change from `unknown` to
`throwing_stub` means the second report observed a wrapper that throws.
It says nothing about a native method's retention. Missing player hashes,
duplicate roles, inconsistent observations and different signature sets
fail the comparison. Report paths and recorded filenames are omitted from
the result.

Read `method_changes.wrappers.changes` for each changed signature and its
`before` and `after` body markers. The reader checks exact membership of
the core list and each hosted group, ignores row order and counts shared
requirements once. Two builds of a synthetic wrapper had identical body
totals but switched which scene event had a throwing removal method.

`method_changes.generated` compares up to 40 generated method observations.
The two projected `onPreRender` field accessors occur only in the wrapper
comparison. Check `compared` and `not_compared` before interpreting an
empty change list. An older reader may have recorded only 19 or 26 methods.
An unverified source reader contributes none. A recorded `not_observed`
can participate in a change, but cannot establish stripping.

`method_changes.targets` compares four other definitions separately, the
injected position and rotation getters and the two command buffer targets.
`method_changes.dispose_call` reports the before and after call markers and
whether both readers recorded the check. These observations can change
even with identical public method markers. Keep them separate from the
42 wrapper signatures.

Use trusted reports and check their file digests against independent
records. The internal digest covers input identities, not every observation.
Matching reports cannot authenticate a wrapper's origin. Require separate
producer records linking it to the same GameAssembly and metadata before
attributing the wrapper to a shipped build. This comparison does not
qualify a metadata layout or authorize launch.

## Compare generated callback dispatch

The `unchanged` count covers wrapper methods. To check whether the retained
Unity 2019 C++ observations also agree, inspect `dispatch_comparison`.
Each side reports `generated_dispatch` for camera pre-render, scene unload
and active scene change independently of wrapper accessors.

* `same_hashes` requires identical callback observations for the same
  recorded CoreModule files. Conflicting observations stop comparison.
* `different_hashes` lists changed observations by callback. For example,
  a change from `callback_dispatch_marker` to `body_only` means the reader
  still found the definition but could no longer identify both the
  expected field access and delegate call.
* `not_comparable` means at least one side lacks eligible source evidence.
  Inspect each side for `not_supplied`, `not_inspected` or `unverified_reader`.
  Older reports without reader eligibility can still supply wrapper evidence.

Comparison checks the recorded player pairing, Unity version evidence and
fragment inventory. It reads only the reports. A difference between two
source sets for the same player warrants checking their provenance. It
cannot establish native stripping, actual delivery or silence after removal.

### Check callback arguments and subscription fields

When dispatch markers agree, inspect `callback_paths.checks` under
`--capabilities` or `callback_path_comparison` under `--compare-reports`.
For example, swapping the previous and new scene arguments can leave
the field read and delegate name intact.

* The three `.invoke` checks look for two reads of the same typed static
  field and an invocation on the second receiver. A `call_marker` requires
  the camera, unloaded scene or previous and new scenes in declaration order.
* For each scene event, `.add` and `.remove` look for the incoming handler
  passed to Combine or Remove respectively, followed by a compare-exchange
  into the dispatcher's field. A `field_marker` uses the type and slot
  within that source set. Slot numbers can differ across builds.

`unresolved` means a required definition is missing or ambiguous, or the
reader cannot identify the field for a subscription check. `not_observed`
means the expected statement pattern did not match. Older eligible reports
without this group show `not_recorded` and contribute no comparable checks.
These are text patterns from the supported Unity 2019 emitter. They do not
establish control flow, subscription success, delivery or removal at runtime.

## Check eye texture allocation

Use `target_allocation` in `--capabilities` or on either side of
`--compare-reports` to trace the [eye renderer's allocation checks](../src/OpenXRBuiltInEyes.cs).
The view uses 16 existing wrapper signatures. The generated-source reader
now checks 14 additional signatures and reuses `IsCreated` and
`GetNativeTexturePtr` from the eye target view.

* Check `limit`, `constructor`, `hide`, `set_mips`, `set_samples` and `create`
  before interpreting readback. The five-argument constructor must take
  `RenderTextureFormat` and `RenderTextureReadWrite` after three integers.
  Its body can forward elsewhere, so a body alone meets the presence check.
* Inspect `created`, `width`, `height`, `format`, `srgb`, `depth`, `dimension`,
  `get_samples`, `get_mips` and `pointer` separately. For example, an intact
  sample-count setter does not establish a working getter.

Older eligible reports show `not_recorded` for the observations their reader
omitted. The comparison rejects partial inventories outside the two historical
layouts and conflicting observations for identical sources. Without eligible
source evidence the generated map stays empty. Even with every marker present,
`allocated` and `linear_argb32` remain unknown. Only a running player can
confirm the requested values and the texture it received.

## Check generated texture lifetime

Use `resource_lifecycle` alongside the allocation and restoration checks.
The Unity 2019 source reader looks for four additional definitions in the
same CoreModule fragments. It records their body classifications under
`bodies` and checks three call patterns under `calls`.

| Check | Required generated statements |
| --- | --- |
| `convert_and_construct` | The five-argument constructor passes format and read/write mode to `GetCompatibleFormat`, then forwards the result with the original dimensions and depth to the graphics-format overload. |
| `create_this` | That overload calls the unique `Internal_Create` symbol on the same receiver. |
| `destroy_zero` | The one-argument `Object.Destroy` forwards the supplied object and a zero delay to the timed overload. |

`call_marker` identifies the contiguous statement pattern in the cooperative
2019 emitter. A different local layout or a changed argument can yield
`not_observed`. Missing, duplicate or conflicting symbols yield `unresolved`.
Read the callee body separately. A call can point to an empty method.
Neither reachability nor texture creation, release timing or destruction
can be inferred from these markers.

`resource_comparison` separates body changes from changes in the calls.
Older inspected reports without the group have state `not_recorded` and
contribute no comparisons. A partial group or conflicting observations
for the same sources invalidate the comparison. These checks add no
wrapper requirements and cannot enable launch.

## Check eye target restoration

Read `eye_target` in `--capabilities` or on each side of `--compare-reports`.
It groups ten observations from the [stereo eye renderer](../src/OpenXRBuiltInEyes.cs).

| Operation | Report keys |
| --- | --- |
| Copy the source camera, draw an eye and read the texture pointer | `copy`, `render`, `pointer` |
| Read and assign the camera target | `read_target`, `bind_target` |
| Save and restore the active texture | `save_active`, `restore_active` |
| Check creation, release the texture and destroy the private object | `created`, `release`, `destroy` |

Check `missing_wrapper_markers` separately from `missing_generated_markers`.
For example, a throwing `restore_active` wrapper prevents that route even
when the original setter has an engine dispatch marker. The single-argument
`Destroy` overload can forward to another method, so a body alone satisfies
its narrow presence check. It does not establish where that call goes.

The seven additional generated observations use the existing hosted signature
rows and the same bounded Unity 2019 source reader. Older eligible reports
show `not_recorded` for those seven. A partial set is rejected. Without
eligible sources the generated map is empty. Matching markers cannot prove
that both eyes rendered, the pointer stayed stable, the active texture was
restored or resources were released.

### Trace active texture save and restore

In the retained Unity 2019 build the public `RenderTexture.active` getter
and setter call `GetActive` and `SetActive`. Both properties therefore show
`body_only` in `eye_target.generated` and appear in its list of missing
direct dispatch markers. Check `texture_bindings` before treating that
as a gap in the generated call path.

| `texture_bindings.calls` | What the reader checks |
| --- | --- |
| `save_active`, `restore_active` | The property getter returns the result of the exact helper and the setter forwards the supplied texture to its helper. |
| `get`, `set` | The static helper bodies resolve the corresponding engine calls, return the texture pointer or pass the texture argument. |
| `read_target`, `bind_target` | The camera target getter returns the result for this receiver. The setter forwards the receiver and new target in order. |
| `camera`, `texture` | The generated camera type agrees across both camera calls and the texture type agrees across all six calls in this build. |

Compare `binding_comparison.bodies` and `binding_comparison.calls` separately.
A changed operand can leave both helper bodies classified as engine dispatch.
Missing or ambiguous definitions leave dependent checks `unresolved`.
An unfamiliar statement pattern gives `not_observed`. Type comparisons
require all participating patterns and report `same_type` or `different_type`
without comparing build-specific suffixes across builds. Older eligible
reports without the group show `not_recorded`.

All six calls and both type checks matched in retained #370 source. These
patterns cannot prove that a player bound a target, rendered an eye or
restored the previous active texture.

## Check camera pose reads

Use `camera_read` in `--capabilities` or on each side of `--compare-reports`
to check four signatures used by the [hosted camera sample](../adapters/Il2CppHosted/Plugin.cs).
The view separates wrapper invocation markers from generated evidence for
`Camera.main`, Unity object equality, transform position and transform rotation.
Equality expects a managed body. The other three expect engine dispatch.

For position and rotation, compare `generated` with `injected`. For example,
a rotation getter with `body_only` and an injected target with
`engine_dispatch_marker` means the reader found the engine call in
`get_rotation_Injected(Quaternion&)` but could not link the getter to it.
A missing or duplicate target instead reports `not_observed` or `ambiguous`.
The position check independently requires the Vector3 overload.

Older reports can show a linked getter while the separate target observation
is `not_recorded`. Without eligible source evidence both maps stay empty.
Conflicting observations for identical source hashes stop comparison.
These checks do not cover active scene selection, object lifetime, frame
timing or the values returned. Camera identity and same-frame pose stay unknown.

### Check Unity object equality

When a camera reference survives scene unload, a managed reference alone
cannot tell the host whether the Unity object still exists. Use
`object_checks` under `--capabilities` to inspect the generated equality
path used by the cooperative sample. The reader follows three additional
CoreModule definitions without changing the wrapper inventory.

| Check | Unity 2019 source pattern |
| --- | --- |
| `equality` | The equality operator forwards both operands to the resolved `CompareBaseObjects` and returns its result. |
| `null_tests` | The comparison tests each operand against null and returns true for two null references. |
| `surviving_operand` | Each single-null branch checks the opposite operand with `IsNativeObjectAlive` and negates the result. |
| `reference_pair` | The final branch compares the two references and forwards the result. |
| `nonzero_pointer` | The liveness helper passes the supplied object to `GetCachedPtr` and compares its result with zero. |
| `cached_field` | The pointer getter reads the receiver's cached pointer and returns it. |

Use `object_comparison.calls` to spot a changed operand even when
`object_comparison.bodies` is unchanged. Missing or duplicate definitions
leave dependent checks `unresolved`. An unfamiliar statement sequence gives
`not_observed`. Reports predating this group show `not_recorded` when they
contain eligible source evidence.

All six patterns matched in retained #370 source. These local text matches
cannot establish which branch ran, native object lifetime, camera identity
or successful reacquisition. The four saved title reports supplied no
comparable generated sources.

### Trace the camera return values

If both dispatch markers match, check `camera_paths.checks` under
`--capabilities`. A getter can still call the right method and discard its
result. `--compare-reports` lists these changes in `camera_path_comparison`
separately from method and target bodies.

| Check | Pattern in the retained Unity 2019 source |
| --- | --- |
| `main.return` | The zero-argument engine call stores a camera pointer and the method returns that local. |
| `position.return`, `rotation.return` | The getter passes its receiver and the address of its zeroed local to the exact injected symbol, then returns the copied result. |
| `position.output`, `rotation.output` | The injected method declares a transform pointer and a Vector3 or Quaternion output pointer and forwards the receiver and output parameter to the resolved engine call. |
| `position.pair`, `rotation.pair` | Both patterns match. Compare the getter local's generated type with the engine call's output type within this build. |

For example, `different_type` flags mismatched suffixes even if both sides
name a Quaternion. Suffixes may change between builds. The reader compares
the resulting classifications across reports, never the suffixes themselves.
An unavailable or ambiguous definition leaves dependent checks `unresolved`.
An unfamiliar body yields `not_observed` and its pair remains `unresolved`.
Older eligible reports without this group show `not_recorded`.

Both retained #370 CoreModule fragments together matched five call patterns
and two type pairs. The four saved title reports have no matching source
inputs to compare. These observations cannot establish what camera or pose
a player returned, or whether both samples came from one frame.

## Check command buffer disposal

The hosted stereo scheduler creates a command buffer, records a plugin event,
executes the buffer and disposes it. `--capabilities` and both sides of
`--compare-reports` expose `command_buffer`. Check the five wrapper invocation
markers separately from the generated dispatch markers for creation, recording
and execution and the bodies of both disposal overloads.

Look in `command_buffer.targets` for `InitBuffer()` and
`IssuePluginEventAndDataInternal(IntPtr,Int32,IntPtr)`. Each key includes
the exact managed return and parameter types. The constructor or recording
method needs a call to the matching generated symbol to earn its own dispatch
marker. For example, if creation is `body_only` and `InitBuffer()` has an
engine dispatch marker, check the link in the constructor. An `ambiguous`
target instead points to duplicate definitions. A missing definition in
inspected text is `not_observed`. Older inspected reports without this
pair say `not_recorded` for both. The reader rejects partial pairs and
conflicting observations for identical source hashes.

`dispose_call=direct_true_marker` means the generated `Dispose()` body contains
a standalone call on `__this` to the unique `Dispose(bool)` symbol with a true
argument. A false argument or a different receiver yields `not_observed`.
Missing or ambiguous definitions yield `unresolved`. Older reports leave this
field `not_recorded`. Without a verified reader the comparison withholds the
generated observations. Even a matching line can be unreachable. Execution,
native resource release and render-thread drain need separate runtime evidence.

## Check render event arguments

The [D3D11 scheduler](../src/OpenXRD3D11Scheduler.cs) records a callback,
ticket and data pointer, executes a command buffer and clears discarded work.
Since callback and data are both pointers, interchanging them can preserve
the signature and every body classification. Check `render_events.calls`
in the capability report or on each side of a retained comparison.

| Check | Unity 2019 generated pattern |
| --- | --- |
| `record_arguments` | The caller validates flags 0 and 2 on its own buffer, then forwards the callback, event ID and data in order to the exact internal symbol. |
| `validate_flags` | The validation call passes the receiver, required flags and invalid flags and returns the result. |
| `issue_arguments` | The internal registration passes the same receiver and the three arguments in order to the resolved engine call. |
| `execute_buffer` | The static execute method passes its supplied buffer. |
| `clear_receiver` | Clear passes its own receiver. |

Read `event_comparison.calls` separately from `event_comparison.bodies`.
The two additional bodies are `ValidateAgainstExecutionFlags` and `Clear`.
The other definitions come from the command buffer checks above.
The reader looks for a single matching call and the retained statement
sequence. Repeated calls or another local layout can yield `not_observed`.
Missing or duplicate definitions yield `unresolved`. Older inspected
reports without this group show `not_recorded` and contribute no comparable
checks. Partial groups and contradictory observations for the same source
hashes fail comparison.

These source checks add no wrapper requirements. They cannot establish
which buffer ran, the identity of a native callback, delivery on the render
thread, or successful cancellation of queued work.

## Check command buffer ownership

Read `buffer_lifetime` in the capability report or on each side of a
comparison. The Unity 2019 reader checks two additional generated definitions,
`Finalize()` and `ReleaseBuffer()`. Their body markers alone cannot show
where the initialization result goes or which object a release targets.

| Check | Cooperative emitter pattern |
| --- | --- |
| `store_pointer` | The constructor stores the local returned by `InitBuffer()` in the same receiver's pointer field. |
| `finalize_false` | The finalizer calls the exact Boolean disposal overload with false. Check the separate `command_buffer.dispose_call` for explicit disposal with true. |
| `release_and_clear` | The Boolean overload calls `ReleaseBuffer()` on itself and immediately clears the pointer field. |
| `release_receiver` | The release implementation resolves the exact internal call and passes its own receiver. |

`call_marker` requires a single matching call site and the expected
statement sequence. Changed locals, a different receiver, repeated calls
or a reordered clear can give `not_observed`. Missing or ambiguous definitions
give `unresolved`. Compare `buffer_comparison.calls` separately from
`buffer_comparison.bodies`. A changed call can leave the body totals intact.
An older inspected report without the group contributes no comparisons
and shows `not_recorded`. The reader rejects partial inventories and
conflicting markers for the same generated source hashes.

These are static patterns in a specific emitter. Even all four together
cannot establish branch reachability, pointer validity, finalizer execution,
successful release or completion of queued rendering work.

## Check scene subscription and teardown

Read `scene_lifecycle` in `--capabilities` or on each side of
`--compare-reports`. Check `sceneUnloaded` and `activeSceneChanged`
separately. A dispatcher can still exist when its subscription methods
throw. The inspector joins five observations by exact signature.

| Missing observation | What to inspect |
| --- | --- |
| `wrapper_add` or `wrapper_remove` | The corresponding wrapper lacks a runtime invoke marker. Check `callback_pairs` for a stub, unavailable input or unrecognized IL. |
| `source_evidence` | No eligible generated-source observations are available. The reader leaves `generated_accessors` empty. |
| `generated_add` or `generated_remove` | The source reader found no unique nonempty body without a recognized exception marker. Check the individual accessor result. |
| `generated_dispatch` | The expected field access and delegate invocation were not both identified in that event's dispatcher. |

An empty `missing_observations` list means only that the selected static
markers were present. A `body_only` observation cannot prove what a method
does. Actual delivery and removal remain unknown. In particular, compare
the two lifecycle entries even if the wrapper and dispatcher counts agree.
Conflicting accessor observations for identical source hashes stop comparison.

The retained cooperative camera and graphics snapshots both have dispatcher
markers for both events. The camera snapshot has four throwing accessor
wrappers and no observed generated accessor bodies. The graphics snapshot
has four runtime invoke markers and four generated bodies. These older
snapshots exercise the signature join in tests only. They do not qualify
an installed title or replace the source eligibility checks.

## Check wrapper identity before interpreting a change

Read `core_wrapper_identity` in `--capabilities` or on each side of
`--compare-reports`. A `name_match` means the candidate declares the exact
managed assembly name `UnityEngine.CoreModule`. A file at the expected path
with another declared name gets `name_mismatch`. Missing or unreadable
identity evidence gets `unavailable`. In the latter two cases all 42
wrapper observations must be unknown. The comparison refuses a report
that attributes a callback marker or even a missing method to such a file.

Check `wrapper_relation` before interpreting a transition:

* `both_absent`, `added` and `removed` describe file presence.
* `different_hash` means the reports describe different wrapper bytes.
  A matching assembly name alone cannot tie either file to this player.
* `same_hash` requires consistent wrapper lengths, name-check outcomes and
  per-signature bodies. A contradiction stops comparison. Check the original
  reports and inspector versions before treating a difference as a regression.

The compiled control places two assemblies built from identical callback
source at the same candidate path in turn. Only the expected assembly name
yields callback markers. Neither result demonstrates delivery or teardown.

## Compare shipped declarations

Add `--manifests` to compare the two files used in [renderer candidate selection](il2cpp-renderer-candidates.md).

```powershell
python -I scripts/inspect_il2cpp.py --game-exe $exe --manifests > declarations.json
if ($LASTEXITCODE -ne 0) { throw 'Inspection failed' }
$m = (Get-Content -Raw declarations.json | ConvertFrom-Json).engine_adapter.il2_cpp.shipped_manifests
$m.assemblies
$m.startup
$m.matched
$m.unmatched
$m.signals
```

Only the selected executable's adjacent `<stem>_Data` folder is used, even with `--player`.
Each regular local file has a 64 KiB limit. The reader checks UTF-8 JSON,
unique DLL names and parallel integer types in `ScriptingAssemblies.json`,
and assembly names under `root` in `RuntimeInitializeOnLoads.json`.
Every startup record counts once, including repeats. Matching appends
`.dll` and compares case exactly. The eight fixed signals report list
membership and startup counts independently. Missing, refused or malformed
inputs leave dependent results null. An observed zero means no declaration
matched. Neither mismatches nor package hints establish stripping, startup
execution, the active pipeline or XR state.

Complete reads have separate SHA-256 values, including malformed files.
These hashes stay outside the player and admission digests. Verify them
separately when comparing reports. The manifest section omits private
names and paths. Keep the full report private.

## Separate dependency failures from wrapper gaps

Add `--capabilities` to include `engine_adapter.il2_cpp.capability_evidence`
with or without the manifest comparison. It counts each exact signature once
across the original rows and the hosted groups. The current 42 signatures
include overlapping scheduler and scene requirements. Missing and unverified
loader counts remain independent of wrapper inspection.

* `dependency_unavailable` means the CoreModule input is absent, refused
  or unusable. Check its artifact state and identity. Unknown signatures
  supply no evidence of API loss.
* `wrapper_gap` lists absent signatures, ambiguity, missing IL and throwing
  stubs separately. Even a stub cannot establish why the API is unavailable.
* Partial unknowns and observed rows still require review of individual
  invocation markers and matching producer evidence. Neither report option
  establishes stripping, native callability or launch eligibility.

## Check paired callback accessors

Read `callback_pairs` under `capability_evidence` with `--capabilities`, or
under `before` and `after` with `--compare-reports`. Comparison recomputes
the pairs from the recorded signatures. For example, if `sceneUnloaded.add`
has a runtime invoke marker but `remove` throws, the pair has a `wrapper_gap`.
Check removal before planning a subscription, even when body counts match.

* `paired_markers` requires static field markers on both `onPreRender`
  accessors, or runtime invoke markers on both add and remove for the
  individual `sceneUnloaded` or `activeSceneChanged` event.
* `wrapper_gap` identifies at least one missing or ambiguous signature,
  missing body or throwing stub. The per-accessor values identify which.
* `unavailable` means both observations are unknown. Other unresolved or
  unexpected combinations, including undecodable IL, are `inconclusive`
  unless there is an explicit gap.

These markers describe wrapper IL only. Callback delivery, removal and
silence after removal require separate execution evidence. Even a complete
pair leaves wrapper provenance, native callability and launch eligibility
unresolved. The synthetic test exchanges two removal bodies while keeping
the body totals fixed. All three pairs were unavailable in each of the four
retained shipped reports.

## Inventory cooperative metadata declarations

Use `--declarations` only on an authorized local fixture copy. This adds
`engine_adapter.il2_cpp.declarations` independently of wrappers, generated
sources and the manifest comparison. The reader uses the 2019.4.31f1 editor
layout in `il2cpp-metadata.h` with metadata version 24. It requires the
single native UnityPlayer PE product version `2019.4.31.23231` observed in
the cooperative camera and graphics chart reports. Missing, conflicting
or different revisions skip table parsing, even within the 2019.4.31 family.
In particular, a Unity 2020.3 version 27 header does not establish the layout.

The only input to the additional reader is the selected copy's
`<stem>_Data/il2cpp_data/Metadata/global-metadata.dat`. Its SHA-256 must
match the controller observation before parsing the same bytes. The 32 MiB
cap, disjoint byte ranges, table row limits and 512-byte string limit
bound the inspection. The reader checks the tables it uses and omits
unrelated names. It does not validate the entire metadata file.

The [21 inspection rows](il2cpp-disco-admission.md) have three different
declaration questions. The same distinctions would apply to a separately
verified 2020 layout if matching metadata became available.

| Rows | What metadata can establish |
| --- | --- |
| 1–7 and 10–17 | Fifteen candidate methods. A declaration match requires a unique CoreModule owner, method name, static or instance form, arity and matching return and parameter types. Only direct by-value type-index joins are resolved. Visibility is reported separately, including nonpublic callbacks. |
| 8–9 | The interop getter and setter project one Camera.onPreRender field. A field name does not establish accessor methods, field type or permissions. |
| 18–21 | Scene subscription methods can match owner, name, static form and arity. The closed UnityAction argument needs separate type construction evidence. These rows can reach only `shape_only` here. |

An unresolved type limits a unique candidate to `shape_only`. Multiple
candidates remain ambiguous. A missing owner or method is an observation
about this inventory. It cannot establish stripping, wrapper availability,
method bodies, native callability or execution. The generic launch refusal
is unchanged.

On the [retained cooperative camera build](../diagnostics/UnityIl2Cpp/README.md#controlled-aot-evidence),
the metadata SHA-256 was
`9e0702e69d34b68d9257b20445a222971704dbcebe5fde12c0c6e342fac7e2f2`.
Rows 1–4 matched public declarations and rows 7, 16 and 17 matched private
declarations. The reader observed the field name for rows 8–9. Seven
method candidates and five owners were unobserved across the other twelve
rows. These counts describe this fixture alone.

### Camera pre-render callback

With `--declarations`, inspect `declarations.camera_callback` alongside
rows 7–9. The reader follows Camera's nested type list within CoreModule,
checks the reverse declaring type and looks for the instance method
`System.Void CameraCallback.Invoke(UnityEngine.Camera)`. A unique field
named `onPreRender` reports `field_type=callback_by_value` only if its
type index directly matches that nested type's by-value index. A different
index leaves the type unknown. It does not prove a type mismatch.

The retained camera build had a public Invoke declaration and an unresolved
field type. With its original generated sources supplied through `--player`,
`generated_dispatch` showed `callback_dispatch_marker` for FireOnPreRender.
Both interop accessor observations were unknown because the cooperative
build lacked a wrapper. The eight camera samples came from LateUpdate.
They do not establish pre-render callback delivery. Getter and setter IL,
generated dispatch and actual delivery remain separate observations.

## Check the generated-source reader

The Python supplement reports `source_reader.format=unity_2019_coremodule`.
Check `eligibility` before interpreting any generated-source observations.

| Eligibility | Meaning |
| --- | --- |
| `eligible` | UnityPlayer has a consistent 2019.x fixed product version. The reader can attempt its Unity 2019 text patterns. |
| `unsupported_unity_version` | A different Unity family, including 2020.3, needs a separately verified reader. |
| `player_version_unknown` | No usable UnityPlayer version. A wrapper version or metadata header alone cannot select this reader. |
| `conflicting_versions` | The controller found contradictory version evidence. Check the build inputs. |

Omit `--player` when the original build is unavailable. The reader still reports
eligibility, but `result` and each `generated_cpp` value are `not_supplied`.
With `--player`, the executable name and four hashes (executable, UnityPlayer,
GameAssembly and global metadata) must match even for an unsupported version.
If either copy is ineligible, `result` and `generated_cpp` are `not_inspected`.
The command skips the source directory, preserves wrapper observations and
records no source hashes. A successful command or a matched player pair alone
does not establish that the reader inspected any source.

For eligible copies, use Unity 2019's original
`Example_BackUpThisFolder_ButDontShipItWithYourGame/il2cppOutput` folder
alongside the original executable. The reader accepts contiguous CoreModule
C++ fragments from the unsuffixed file, up to 32 files, 16 MiB each, 64 MiB
total and 4,096 directory entries. Linked paths and missing source sets fail
this read. A completed read reports `inspected`. Check each method's markers
separately. Eligibility and inspection do not authenticate the emitter,
establish native callability or change launch support.

## Check the hosted wrappers

Use the same JSON from either command. The controller groups the pinned adapter's selected requirements under `engine_adapter.il2_cpp.hosted_capabilities`. A failure in one group leaves the others visible.

```powershell
$groups = $report.engine_adapter.il2_cpp.hosted_capabilities
foreach ($group in $groups.PSObject.Properties) {
    $group.Name
    $group.Value | Select-Object wrapper_status, reason, next_step
    $group.Value.required_methods | Where-Object body -ne runtime_invoke_marker |
        Format-Table body, signature -Wrap
}
```

| Group | Selected checks |
| --- | --- |
| `render_targets` | Maximum size, five-argument linear texture constructor, creation, validation, native pointer, camera binding, active texture save/restore and release |
| `object_lifetime` | Hide flags and the single-argument destroy overload used for private objects |
| `render_scheduler` | Command buffer construction, both disposal methods, plugin event recording and execution |
| `scene_callbacks` | Both scene dispatchers and both directions of each event subscription |

**Wrapper status is scoped to IL markers.** `supported` requires a runtime invocation marker on every exact signature in that group. `unavailable` identifies unreadable CoreModule input or a required signature that is missing, ambiguous, bodyless or a recognized throwing stub. `unverified` means that at least one body lacks the expected marker without a definite gap. A managed forwarding overload, delegate or alternate generator can produce that result. Check the individual rows before changing retention settings. The inspector cannot determine the cause of stripping.

The new rows share the existing bounded metadata pass. The five-argument exception applies only to `RenderTexture::.ctor`. The optional generated C++ correlation still covers the original 21 methods in `interop_methods`. Wrapper status alone establishes neither native callability nor safe teardown. Inspection leaves `launch_supported` false and never opens an XR session.

## Interpret the evidence

- Check the controller route, native export pair, metadata header and loader file lists first. The eight loader pins cover selected binaries. A match leaves configuration and the rest of the package unverified.
- `body` records what the data-only IL reader saw at an exact public signature. A missing or unreadable assembly gives `unknown`. A readable assembly lacking the signature gives `not_observed`. A recognized unconditional throw gives `throwing_stub`. An invocation, delegate or static-field marker records a reference in the IL. `other_il` includes managed fallbacks. No control-flow or binding proof is implied.
- `generated_cpp` looks for an emitted definition with the matching signature comment and symbol in a single fragment. `body_only` records the definition. Engine markers require an in-body resolver and invocation, following the named internal dispatch for plugin events, buffer construction and injected pose getters. Callback markers require both the expected field access and delegate invocation. The generated field accessors for Camera.onPreRender have no corresponding C++ methods.
- `observation` summarizes each row independently. Always check both Dispose overloads and both subscription directions alongside the scene callbacks. A missing marker may reflect stripping, a different emitter, incomplete sources or a different implementation. Engine availability and callback delivery stay unknown.
- `offline_evidence.identity_sha256` hashes compact sorted-key JSON containing the controller input digest, four player hashes, CoreModule wrapper hash and generated file hashes. Incomplete controller inventory leaves this digest null. Compare the hashes against the build producer's retained evidence. The directory layout and player comparison cannot authenticate the supplied C++ or prove that the wrappers came from this build. This report covers selected methods and records no runtime qualification.

## Retained examples

See the [four installed player inventories](il2cpp-candidate-inventory.md) for the limits of evidence from builds shipped without generated interop wrappers.

The [camera report](../diagnostics/Il2CppAdmission/camera.json) and [graphics report](../diagnostics/Il2CppAdmission/graphics.json) are the original `engine_adapter.il2_cpp` objects from the retained hosted camera and d967fdd graphics copies. They predate the grouped checks. The inspector never reads these snapshots. Both have metadata version 24 and matching loader pins.

| Observation | Camera | Graphics |
| --- | --- | --- |
| Main camera, position and rotation | Engine dispatch markers | Engine dispatch markers |
| Pre-render and both scene dispatchers | Callback markers | Callback markers |
| Scene event add and remove | Four throwing stubs | Four generated bodies |
| Buffer constructor and Dispose(bool) | Missing constructor and throwing disposal | Engine dispatch and disposal body |
| IssuePluginEventAndData and ExecuteCommandBuffer | Declarations, no matching C++ bodies | Both linked engine dispatches |

Run `python -B tests/test_il2cpp_admission.py` after the Release build for synthetic offline controls. The cooperative fixture's existing `check_aot_faults.py` exercises the same scheduler definition and dispatch reader.

Run `dotnet run --project tests/HostedCapabilities -c Release` on Windows for data-only CLI tests. Append `-- CAMERA_EXE GRAPHICS_EXE` with the two retained hosted paths to compare their wrapper reports. The camera copy has unavailable scheduler and scene groups. Both groups have the required markers on the graphics copy. The graphics copy's maximum texture size query and single-argument destroy wrapper have other IL, leaving texture and object lifetime evidence unverified even on this previously exercised build.
