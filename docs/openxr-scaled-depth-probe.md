# Controlled scaled-depth player fixture

The packaged Built-in D3D11 Mono player passed the R16 check at
`-ugevrDepthScale=1.25` with a private scripted OpenXR loader. The
[earlier matched-depth run](openxr-d3d11-depth.md#scoped-result-and-replay-for-258)
used identity scale.

## Controlled result for #453

On 19 December 2026, the probe and package from `051ca901` ran with
Unity 2019.4.31f1 (`bd5abf232a62`). The D3D11 editor used an RTX 3080.
The player used Microsoft WARP `1414:008c`. Both reported one supported
`Unlit/Color` pass. This result applies to that frozen package only.

| Observation | Recorded result |
| --- | --- |
| Camera and color | Eight ordered pairs on passes 3–10. All 16 eye draws retained the 0.05 m and 10 m clips, 64 mm IPD and expected marker positions. |
| Depth | Both eyes supplied DXGI 19 with no write refusal. The loader checked 7,056 reversed D24 samples with submitted endpoints of 12.5 m at device zero and 0.0625 m at one. |
| Last sample | Replay decoded raw D24 `2050062` as 0.39500006 m with the camera clips and 0.49375008 m with the submitted range. |
| Stale calibration | Changing the near clip to 0.1 m triggered the expected mismatch before another eye draw. Two frames ended empty. Tick 11 drained as `Skipped` with zero destruction errors. |

The replay agreed with the player result. It calculated a shift of
4.14785 pixels for a synthetic 16 mm translation. No compositor image
was measured. This run did not test a game, external runtime or headset.
Editor, player, runner and wrapper exited zero. Cleanup removed the
temporary project and found no remaining owned processes.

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

## Exclusive observation procedure

Each new run requires separate review, authorization and an exclusive validator.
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
