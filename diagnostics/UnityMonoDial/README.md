# Private Unity Mono dial fixture

This is a default-off component for a cooperating Windows x64 Unity
2019.4.31f1 Mono host. It uses the same [authored dial and extension](../../sdk/examples/component-lookup/README.md)
and [retirement checks](../UnityIl2CppDial/DialRetention.cs) as the IL2CPP
fixture. No general authoring gate is enabled. No player or editor launch,
automatic scene hook, device lookup or runtime setup is included.

## Offline check

From the repository root on Windows with .NET 10, .NET Framework 4 and
Unity reference assemblies, run `powershell -NoProfile -File diagnostics/UnityMonoDial/Test.ps1`.
Override `-UnityManaged` with the directory containing UnityEngine.dll and
UnityEngine.CoreModule.dll. [Stage.ps1](Stage.ps1) takes a fresh destination
and reuses the component example's staging. It adds only the shared retirement
helper and two Mono sources. It does not copy the IL2CPP player or builder.

The script compiles the Mono, IL2CPP and editor guard branches against
Unity references. [MonoChecks](MonoChecks.cs) then steps the actual
[workflow](MonoDialFlow.cs) on .NET with the existing authoring stand-ins
and simulated unloads. It checks default-off behavior, duplicate entry,
same-ID replacement, and missing, duplicate, wrong-scene and still-live
notifications for both unloads. Disposing the iterator must remove the
callback even while waiting. These are offline checks only. Real Mono
execution, Unity destruction timing and scene event ordering remain unverified.

## Explicit owner boundary

[MonoDialProbe](MonoDialProbe.cs) has no Start routine. A cooperating
driver in a separate persistent scene would need to invoke and step
`RunOnce(report, explicitlyEnabled: true)` on the Unity owner thread.
The default call returns without touching the engine. The opted-in branch
requires a standalone Mono build, matching platform and version, an active
component and a non-null reporting callback. Retain the driver through
both unloads and dispose the iterator on that same thread if interrupted.
Foreign advancement, current-value access and disposal are refused before
entering the coroutine. The owner still needs to resume or dispose it.
Disable or destruction
removes the Unity callback and requests cleanup of any remaining private
scene. An interrupted run cannot count as successful cleanup.

The first private scene contains a single approved leaf with an unused
operation. An exact unload callback and destroyed target must invalidate
that operation. The second scene repeats the literal scene, object and
type selector. Both the retired scope and a foreign handle must fail
before the fresh approval changes Level to 37 and invokes Capture once.
Completion requires a second matching unload and destroyed replacement.
No target is selected by name alone or discovered in the host's scenes.
