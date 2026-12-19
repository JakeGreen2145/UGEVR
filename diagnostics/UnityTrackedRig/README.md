# Private tracked rig player

This fixture drives the [cooperative rig coroutine](../../sdk/examples/UnityTrackedRig/RigProbe.cs)
in a private Windows x64 Unity 2019.4.31f1 player. Mono remains the default.
The driver requires exactly one backend-specific argument. Duplicate or
mixed consent leaves the probe inactive. Its host supplies synthetic
poses to three dedicated child transforms. There is no scene search, live
device, headset, injector or package setup. The native library named
`UGEVR.OpenXR.dll` here is the example's three-export pose publisher.
Never substitute a packaged host or copy this library into a game.

## Retained headless player results

On 19 December 2026, two separately built Win64 players passed the
[ordered replay](verify.py) with unchanged prelaunch identities.

| Backend and tested revision | Retained run | Evidence |
| --- | --- | --- |
| Mono #489, `382ca163` | `tracked-rig-382ca16` | Nine lifecycle events with the compiled managed pose client. |
| IL2CPP #578, `edea2855` | `il2cpp-rig-edea285` | The IL2CPP backend marker followed by the same nine events, with the client compiled from source. |

Each player delivered three callbacks in generation 7 across reset and
motion. After deferred right-target destruction the surviving targets
stayed unchanged. The first scene unloaded, retired work was refused and
generation 8 delivered two callbacks before disable and the second unload.
Staging, editor, player and replay each exited zero in both runs. Cleanup
found no remaining owned processes.

The same private publisher delivered synthetic head poses through the
native callback. The cooperating host supplied both grips directly.
These results cover only the authored targets in those builds. They do
not establish headset tracking, rendering, attachment to installed players
or callback retention in another stripped assembly.

## Offline

From the repository root with the [example prerequisites](../../sdk/examples/UnityTrackedRig/README.md)
and Python 3.11+, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityTrackedRig/Test.ps1`.
The script resolves the x64 build tools and Windows SDK for the example,
then restores the caller's environment. No developer prompt is required.
This calls the existing example tests on both managed runtimes, then compiles
the staged driver and builder against references and checks synthetic replay
inputs. Stand-ins count three writes per first target and two per replacement.
They cannot establish Unity object destruction or scene callback timing.
The same entry point also stages the IL2CPP variant, compiles its player
and editor branches against references and tests both replay formats.
Reference compilation cannot verify AOT code generation, reverse P/Invoke
or native callback delivery in Unity.

## Separately authorized Mono player proof

Only the exclusive validator may run the following sequence after admission.
Use one clean reviewed checkout and an absent disposable project root.
Verify both private outputs from the reviewed example's `bin/Release/net35`
before staging. Use a separate directory containing those two pinned DLLs
if transferring the outputs. No compiler is required during source staging.

1. Run `Stage.ps1 -Destination <root> -PoseDirectory <private outputs>`
   from this directory. Verify the staged managed client and native publisher
   match those inputs. Keep all project files and original logs.
2. Use the approved editor with
   `-batchmode -nographics -quit -buildTarget Win64 -projectPath <root> -executeMethod BuildRig.Build -logFile <root>/editor.log`.
   Require a successful build and numeric exit zero. Before launching,
   retain `verify.identities(Path("<root>"))` from [verify.py](verify.py).
   Confirm the staged publisher is the only native plugin.
3. Invoke `<root>/Player/Rig.exe` once with
   `-batchmode -nographics -ugevrRigProbe -logFile <root>/player.log`.
   Verify exact arguments separately. The driver stays inactive without
   consent and does not terminate a nonparticipating host.
4. Require three generation 7 callbacks including reset and motion, deferred
   right-target destruction across a frame, unchanged head and left targets,
   and one matching first unload. All first targets must be destroyed.
   Generation 8 starts with untouched targets and receives two callbacks.
   Retired work must fail before and after motion. Require disable, second
   matching unload, destroyed replacement targets and retired private host.
5. Record observed numeric `buildExit`, `playerExit` and the original
   `before` dictionary in fresh `<root>/result.json`. Run
   `python -B verify.py <root>` from this directory. Replay compares the
   ordered log and retained inputs. It does not establish process provenance.

Use passive limits of 60, 1800, 90 and 60 seconds respectively for staging,
editor, player and replay. Stop on first discrepancy. Timeout fails. No
forced termination or retry. Retain custody through verified cleanup of
all owned processes.

## IL2CPP player prerequisites and proof

This variant needs a separate authorization, a fresh project, Windows
IL2CPP support for the same editor, MSVC x64 and the Windows SDK. Reuse
the Mono procedure's isolation, deadlines, numeric exits, cleanup and
all nine lifecycle events. Replace the following steps for IL2CPP.

1. Stage with `Stage.ps1 -Il2Cpp -Destination <root> -PoseDirectory <private outputs>`.
   Only the reviewed native pose publisher comes from that directory.
   The project compiles [PoseClient.cs](../../sdk/managed/PoseClient.cs)
   directly so the static dispatch method carries the AOT callback
   attribute. Verify no precompiled managed pose plugin was staged.
2. Use `-executeMethod BuildRig.BuildIl2Cpp` with the same headless Win64
   editor arguments. Require IL2CPP, Low managed stripping and engine
   stripping. Before launch capture `verify.identities(Path("<root>"), il2cpp=True)`.
   This includes GameAssembly, global metadata, player executable, UnityPlayer
   and the sole matching publisher. Keep the original build and logs.
3. Pass exactly one `-ugevrIl2CppRigProbe` instead of `-ugevrRigProbe`.
   Require the leading `UGEVR_RIG backend=il2cpp windows=x64 unity=2019.4.31f1`
   marker followed by the same ordered reset, loss, replacement and unload
   checks. Save the original prelaunch dictionary and exits as above.
4. Run `python -B verify.py <root> --il2cpp`. Replay rejects a Mono receipt,
   mixed backend inputs, missing or changed AOT artifacts and stale traces.
   This controlled source fixture cannot establish API retention in a
   different build or enable attachment to an installed player.
