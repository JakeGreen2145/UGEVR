# Private Mono dial player

This extension stages the [opt-in component](../UnityMonoDial/README.md)
and a separate driver scene. Neither staging nor testing starts Unity.
The component example and original scene flow remain shared. The driver
does not register a global startup hook, install a plugin or scan scenes.

## Offline checks

Run `powershell -NoProfile -File diagnostics/UnityMonoDialPlayer/Test.ps1`
from the repository root with the base suite prerequisites and Python 3.11+.
The script runs the base suite, compiles the staged player and editor
sources against Unity references, then substitutes a stand-in probe to
exercise the actual driver iterator. Controls cover missing and duplicate
consent, unsupported builds, success, missing probe, exception, interruption
and disposal. Synthetic replay tests check ordered messages, exit values
and changed inputs. These checks cannot establish Unity event ordering.

## Separately authorized player proof

Use a fresh, absent project root on Windows. [Stage.ps1](Stage.ps1) takes
`-Destination <root>`. Retain that project and both original logs. Only
the assigned validator may perform the following steps after admission.

1. Use Unity 2019.4.31f1 with
   `-batchmode -nographics -quit -buildTarget Win64 -projectPath <root> -executeMethod BuildMonoDial.Build -logFile <root>/editor.log`.
   Require a successful Windows x64 Mono build and numeric exit zero.
2. Before starting the player, retain the output of
   `verify.identities(Path("<root>"))` from [verify.py](verify.py).
   This covers the executable, UnityPlayer and managed Assembly-CSharp.
3. Invoke the disposable `<root>/Player/MonoDial.exe` once with
   `-batchmode -nographics -ugevrMonoDialProbe -logFile <root>/player.log`.
   With no exact switch or more than one, the driver stays inactive and
   does not quit the host. The probe checks the Mono runtime, platform,
   version and owner thread before creating either additive scene.
4. Require an unused approval invalidated on the first matching unload,
   refusal of the old handle against the same selector, one fresh edit
   and capture of 37, a second matching unload and natural exit zero.
   Write a fresh `<root>/result.json` containing the original `before`
   dictionary and observed integer `buildExit` and `playerExit`.
   Run `python -B diagnostics/UnityMonoDialPlayer/verify.py <root>`.
   Replay checks retained evidence only. Verify process provenance and
   absence of owned descendants separately.

Stop on any discrepancy. Passive deadlines for staging, editor, player
and replay are 60, 1800, 90 and 60 seconds respectively. Timeout fails.
Do not force termination or retry. Keep custody until cleanup is verified.
No graphics, game integration or arbitrary component lookup is covered.
