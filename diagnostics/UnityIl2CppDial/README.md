# Private IL2CPP dial and unload fixture

This follow-up to the [cooperative lookup example](../../sdk/examples/component-lookup/README.md)
adds a disposable Windows x64 player driver and a read-only log check.
It does not enable IL2CPP operations in the general authoring browser.

## Controlled IL2CPP player result

On 2026-12-19 the independent validator ran `il2cpp-dial-7aa96da` once
at [7aa96da](https://github.com/JakeGreen2145/UGEVR/commit/7aa96da75501ab50ce6529e2440496be1f997d74).
The private Windows x64 Unity 2019.4.31f1 IL2CPP build and player ran in
batch mode without graphics. Staging, build, player and independent replay
all exited zero. Replay matched the ordered trace and all four prelaunch
file hashes. Cleanup found no remaining owned processes.

The player found the retained `Level` accessors and `Capture()` method,
set the dial to 37 and captured 37 once. It refused replay, revoked handles
and an ambiguous lookup. One matching scene unload destroyed the target
of an unused approval. A replacement with the same selector rejected the
old handle. Fresh approval produced one capture of 37 before the second
scene unloaded.

## Separate Mono player result

IL2CPP exercised explicitly retained metadata in an ahead-of-time build.
The [#475 Mono driver](https://github.com/JakeGreen2145/UGEVR/pull/475)
exercised the same handle lifetime in a managed player. The fresh run
`mono-dial-1a5a319` at [1a5a319](https://github.com/JakeGreen2145/UGEVR/commit/1a5a319533c6b69ddf67bfc516333b3abce9cdac)
used exactly one `-ugevrMonoDialProbe` flag. Independent replay verified
all five `UGEVR_MONO_DIAL` markers in order.

1. `first=unique approval=unused`
2. `unloaded=first unused=destroyed`
3. `sameSelector=true stale=refused level=37 captured=37 calls=1`
4. `unloaded=replacement complete`
5. `complete`

All four stages exited zero and no owned processes remained. The earlier
`mono-dial-8b60ed7` attempt remains **failed**. Its player exited zero,
but replay exited 1 because Unity appended one ASCII space to each marker.
The corrected reader accepts a bare marker or one trailing ASCII space.
The pass belongs to the fresh build and run.

Both results cover only the supplied component in cooperative headless
players. Neither establishes graphics behavior, general game support or
recovery of stripped members. The validator retained the original logs
and process records outside the repository.

## Offline checks

From Windows PowerShell with .NET 10, Python 3.11+, .NET Framework 4
and Unity 2019.4.31f1 reference assemblies, the offline entry point is
`powershell -NoProfile -File diagnostics/UnityIl2CppDial/Test.ps1`.
It stages sources, compiles the player and editor branches against
references, [checks the staged linker declarations and compiled dial
signatures](Prelink.cs) without loading Unity, runs the CLR model and exercises the log verifier with
synthetic inputs. It never launches Unity. Defining ENABLE_IL2CPP for
reference compilation does not run the AOT compiler.

## What the fixture checks

- [Stage.ps1](Stage.ps1) requires a new directory. It reuses the example
  sources and retention list unchanged, then adds a driver, the unload
  checks and an editor-only builder.
- [BuildDial.Build](BuildDial.cs) checks the disposable project marker,
  selects the 2019.4.31f1 Windows x64 IL2CPP backend, Low managed stripping
  and engine stripping. It makes one named driver scene. The standalone
  [driver](DialPlayer.cs) requires the explicit `-ugevrDialProbe` argument.
  Its success trace is compiled only into a non-editor IL2CPP player.
- [DialRetention](DialRetention.cs) checks public declared metadata for
  the dial's integer property and parameterless void method. The original
  component probe must demonstrate the actual edit, method effect,
  destruction, ambiguity refusal and cleanup. No arbitrary method invocation
  is exposed. This tests a deliberately retained type, not automatic recovery
  of stripped methods in another application.
- The driver then holds an unused approval through an additive scene
  unload. Exactly one callback for that scene and Unity destroyed-object
  semantics must precede the refused operation. A new scene with the same
  name and selector must reject the foreign handle. Its fresh approval
  must succeed exactly once and the replacement must unload.

## Late reflected reads on the Unity thread

The separate `-ugevrDialLateProbe` mode exercises a fixed retained getter.
Exactly one dial switch is required. Missing, duplicate or mixed switches
leave the driver inactive. The original `-ugevrDialProbe` trace and replay
remain separate. Neither earlier player result covers this mode.

The driver owns two successive additive scenes with the same selector.
Each generation begins with an unsubscribed LateUpdate. The next two
LateUpdates read `ProbeDial.Level` using cached `PropertyInfo.GetValue`
on the exact approved component. Only the existing typed approval sets
37 and captures it once between the reads. Two more consecutive ticks
witness silence after removal. A matching unload closes the scope. The
driver challenges the retired callback after destruction, then challenges
the old callback, handle and generation against the fresh lifetime.

Replay expects ten numbered ticks, one managed owner thread, two distinct
nonzero instance IDs and two matching retirements. Only the unload boundary
permits a frame gap. The coroutine fails after 120 elapsed frames and
propagates callback failures to a nonzero exit. A separate wall deadline
is required for stalls. The model deliberately reuses an ID to check that
the handle gate is independent of numeric identity.

### Separately authorized headless proof

Use one exact clean checkout and a fresh private project. These phases
require separate review and authorization. Record actual tool paths,
arguments, working directories, environment and signed build evidence.

1. From this directory run `Stage.ps1 -Destination <root>`. Use that
   absolute project root as the editor working directory. With the approved
   Unity 2019.4.31f1 IL2CPP editor use
   `-batchmode -nographics -quit -buildTarget Win64 -projectPath <root> -executeMethod BuildDial.Build -logFile <root>/editor.log`.
   Preserve the full project and original build log. For a split build
   authenticate the producer and complete Player inventory independently.
   Rehash the separate disposable copy before use. Never run in the cache.
2. Before player launch retain `before = verify.identities(root)` and pin
   `verify.inventory_digest(before)` independently of result.json. From the
   private root invoke `Player/DialProbe.exe -batchmode -nographics -ugevrDialLateProbe -logFile <root>/player.log`
   once. Require numeric zero exits, no forced cleanup and verified closure.
3. Preserve result.json as below and independently hash the original raw
   player.log at collection. From the repository root replay with
   `python -B diagnostics/UnityIl2CppDial/verify.py <root> --late <before-sha256> <log-sha256>`.
   Supply both pins from the independent records. Replay checks the same
   bytes it parses. The offline controls re-pin malformed traces to test
   callback semantics separately from file integrity.

This is a cooperative AOT reflection and lifetime check only. It cannot
qualify an installed title, attachment, graphics or arbitrary reflection.

## Evidence boundary

An editor build or player run requires separate authorization and an
isolated, freshly staged root. No launch or submission is part of these
checks. For any future authorized validation, retain the original staged
sources, editor and player logs, toolchain identity and both process exits.
Before the first player invocation, capture `verify.identities(root)`
for the executable, GameAssembly, UnityPlayer and global metadata.
Keep these hashes in the `before` field of a new result.json alongside
integer `buildExit` and `playerExit` from that run. Preserve player.log
unchanged. Use `python -B diagnostics/UnityIl2CppDial/verify.py <root>`
for read-only replay. This compares retained inputs and ordered events.
It cannot authenticate log provenance or prove execution from synthetic
files. Failure, timeout, missing records or incomplete cleanup cannot count
as a player pass.
