# Controlled scaled-depth player fixture

This separate R16 experiment is for the packaged Built-in D3D11 Mono
injector and a private scripted OpenXR loader. It has offline controls only.
The [original matched-depth observation](openxr-d3d11-depth.md) used identity
scale. Its evidence cannot establish the result of this experiment.

## Offline checks

Run these from the repository root in Windows PowerShell.

```powershell
./scripts/Test-OpenXRDepth.ps1
./scripts/Test-OpenXRProbeLoader.ps1
./scripts/Test-UnityOpenXRProbe.ps1
./scripts/Test-UnityOpenXRProbeReport.ps1
```

Without player switches the Unity script compiles against local reference
assemblies only. The loader contract runs CPU WARP cases for scaled metadata,
wrong identity endpoints, a wrongly scaled raster and missing rejection.
The receipt controls vary the clip, generation, IPD, sample, refusal order,
empty ends, draw count and cleanup independently.

## Exclusive observation proposal

A separate review, authorization and exclusive validator are required.
Use an isolated exact checkout, a matching pinned distribution containing
the scale control, the pinned Unity 2019.4.31f1 graphical D3D11 editor
and only the private scripted loader with the 1414:008c WARP player.
Use the matched probe shader, device, conflict and staging safeguards.
Do not combine with baseline matched depth, bindings, actions or any
other cycle. No SteamVR or external runtime.

```powershell
./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -ScaledDepth -InjectorArchive $archive -ArchiveSha256 $sha256
```

The fixture supplies `-ugevrDepth -ugevrDepthCheck=0.05,10,reversed
-ugevrDepthScale=1.25`. It observes the injector after each scheduled pair.
It never pumps the owner. Require all of the following in one process.

1. Observe the original 0.05 and 10 metre camera clips in all 16 eye
   callbacks at one unit per metre and eye positions of plus/minus 32 mm.
   Each released color slice must show the correctly positioned moving
   white marker. Both views must retain the located poses and field of view.
2. Check reversed D24 against the cube front face at 0.395 m and clear
   background. The loader decodes 21 by 21 interior samples per eye for
   eight pairs using the actual layer endpoints at device zero and one,
   12.5 and 0.0625 m. Each submitted distance must be within 0.000125 m
   of 0.49375 m. A synthetic lateral translation of 16 mm at focal length
   128 pixels gives a displacement of 128 * 0.016 / 0.49375, about 4.148
   pixels. This is a numerical known-plane reprojection from the layer.
   No external compositor consumes the layer or produces a warped image.
3. After eight ordered completions, the fixture deliberately changes the
   desktop near plane to 0.1 m. Only the exact stale-clip refusal on the
   next pass is expected. Reject any additional eye draw, layer, replacement
   or runtime fallback. Require the rejected prediction and outstanding
   prediction to end empty, then tick 11 Skipped with successful destruction.
   The observer restores its changed clip only if it still owns that value.
4. Require the full log and binary hashes, shader and WARP records, independent
   numeric zero exits and cleanup reconciliation. Stop on any unexpected
   result, retain failures and keep custody until all owned descendants are
   reconciled. No automatic retry or process termination.

For offline replay use the retained player log and the recorded numeric
player exit with `Read-UnityOpenXRProbe.ps1 -Injected -MatchedDepth -ScaledDepth`.
The reader recomputes both distances and the displacement for the final
raw sample. The native observer checks all 7,056 samples. Missing or
inconsistent evidence is a refusal. Review the independent editor, player,
wrapper and cleanup evidence separately.
