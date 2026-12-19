# IL2CPP renderer candidates from shipped manifests

**Inspect Disco Elysium first for renderer fit.** In this 2026-12-19 sample
it has both manifests, all startup records match listed assembly names, and
neither manifest names the selected render pipeline or XR packages.
Car Mechanic Simulator 2021 has the [smallest inspection inputs](il2cpp-candidate-inventory.md#build-observations)
but includes two HDRP startup declarations.

The [controlled hosted renderer](../adapters/Il2CppHostedStereo/Plugin.cs)
requires Built-in rendering, Linear color, Direct3D 11, an exclusive main
camera and no loaded OpenVR module. Its [verified chart](../diagnostics/Il2CppHostedStereo/restart.md)
also has fixture-specific content and identity checks. **None of the four
installations is qualified for that route.** These files cannot establish
any of those runtime conditions or rule out a custom pipeline.

## What the manifests declare

The counts below compare `ScriptingAssemblies.json` with
`RuntimeInitializeOnLoads.json` in each matching data directory.
The denominator counts startup records, including repeated assembly names.
A match means that the record's `assemblyName` plus `.dll` appears exactly
in the assembly list. A mismatch does not establish stripping.

| Title and Unity asset tag | Unique names | Matched startup records | Selected pipeline package names and startup counts | Selected XR package names and startup counts |
| --- | ---: | ---: | --- | --- |
| Disco Elysium 2020.3.12f1 | 134 | 17/17 | None listed | None listed |
| Car Mechanic Simulator 2021 2020.3.49f1 | 105 | 5/6 | Core 1, HDRP 2 | None listed |
| PowerWash Simulator 2020.3.48f1 | 162 | 32/42 | Core 1, URP 1 | Management 2, OpenXR 0 |
| Ori and the Will of the Wisps 2018.4.24f1 | Unknown | Unknown | Both files absent | Unknown |

The selected names are `Unity.RenderPipelines.Core.Runtime`,
`Unity.RenderPipelines.HighDefinition.Runtime`,
`Unity.RenderPipelines.Universal.Runtime`, `Unity.XR.Management` and
`Unity.XR.OpenXR`. A zero means the assembly is listed without a matching
startup record. All three available lists include `UnityEngine.CoreModule`,
`UnityEngine.XRModule` and `UnityEngine.VRModule`. Generic module names do
not establish an active XR session. No startup record proves execution.

## Evidence boundary

Only the two named JSON files were copied to temporary local storage, with
a 64 KiB limit per file. Copies matched a second source read. Each available
assembly list had distinct names and an equal number of type entries. Each
title's global metadata SHA-256 matched the earlier admission report before
and after the comparison. The [admission digest](il2cpp-admission.md) excludes
these JSON files, so their hashes are recorded separately. Local paths, raw
reports and game-specific initialization methods are omitted.

| Title | Assembly manifest SHA-256 | Startup manifest SHA-256 |
| --- | --- | --- |
| Disco Elysium | `a3f4042f2a41c982abf98029d689f91f356910d154280a59d085760aed15fb0f` | `77e858ba9e78871931c4a86a6b6a0626c523a9963dfddc13a59e39199de85025` |
| Car Mechanic Simulator 2021 | `86aa8cc9031faef385401058be6c9de2c413ddf0e2bba2dd3c63a4105ed21127` | `9805e94dbb0d270e0a147bb73f2dc01dd8a4e556b9e4e39e463446c4636d1258` |
| PowerWash Simulator | `3f80dc62091fc3e810b954ad680727d0c7412e36543224e4b123f45d4417a8ea` | `67692b8428580fc9e346a32cc90e3d67fa360aa63a7d2ee74b27548c9cfed8dc` |

The [Disco Elysium admission excerpt](il2cpp-disco-admission.md) maps the
unresolved signatures to the controlled renderer. The next decisive offline
evidence for renderer fit would be existing
producer records identifying the configured pipeline and graphics settings
for the same build. Method bodies remain unknown across all four titles.
Assembly names cannot replace matching interop wrappers or producer AOT
evidence. No wrapper generation, installation, target loading or player
execution took place.
