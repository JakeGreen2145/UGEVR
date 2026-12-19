# Private tracked rig player

This fixture drives the [cooperative rig coroutine](../../sdk/examples/UnityTrackedRig/RigProbe.cs)
in a private Windows x64 Unity 2019.4.31f1 Mono player. The driver runs
only with exactly one `-ugevrRigProbe` argument. Its host supplies synthetic
poses to three dedicated child transforms. There is no scene search, live
device, headset, injector or package setup. The native library named
`UGEVR.OpenXR.dll` here is the example's three-export pose publisher.
Never substitute a packaged host or copy this library into a game.

## Offline

From the repository root with the [example prerequisites](../../sdk/examples/UnityTrackedRig/README.md)
and Python 3.11+, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityTrackedRig/Test.ps1`.
The script resolves the x64 build tools and Windows SDK for the example,
then restores the caller's environment. No developer prompt is required.
This calls the existing example tests on both managed runtimes, then compiles
the staged driver and builder against references and checks synthetic replay
inputs. Stand-ins count three writes per first target and two per replacement.
They cannot establish Unity object destruction or scene callback timing.

## Separately authorized player proof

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
all owned processes. No live player result is claimed here.
