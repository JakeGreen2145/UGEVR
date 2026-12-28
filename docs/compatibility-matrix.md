# Controlled rendering compatibility

## What passed

By 22 December 2026, controlled Unity test players had exercised all **24 rendering combinations** on an RTX 3080 with simulated VR hardware. The matrix combines two scripting backends (Mono and IL2CPP), three render pipelines (Built-in, URP and HDRP), two graphics APIs (Direct3D 11 and 12) and two runtimes (OpenVR and OpenXR).

The last Direct3D 12 OpenVR tests covered [URP](https://github.com/JakeGreen2145/UGEVR/pull/990) and [HDRP](https://github.com/JakeGreen2145/UGEVR/pull/1066). The [OpenXR prediction experiment](https://github.com/JakeGreen2145/UGEVR/pull/1091) illustrates why submission throughput and visible presentation need separate measurements.

The runs span different player builds and test harnesses. They establish specific rendering paths, not universal retail compatibility or a single release passing every combination. For game results see [software status](software-status.md).

## Historical inventory and replay

> **Historical SteamVR evidence.** The [driver audit](driver-isolation-audit.md) found both unityvrtest and SlimeVR in all five named diagnostic sessions, ten gameplay runs and three example stack sessions. These historical results do not establish driver isolation. See [current simulator admission requirements](software-status.md#headset-coverage).

[Issue #44](https://github.com/JakeGreen2145/UGEVR/issues/44) covers 24 combinations of two scripting backends, three rendering pipelines, two VR runtimes and two graphics APIs. The offline inventory records only observations from packaged Unity stack players. Each observation retains its own Unity version, player and adapter hashes, package identity, stack options and run ID. A successful replay establishes evidence for that controlled build only.

## What the other rendering checks establish

The original packaged-stack inventory counts a combination only after the packaged stack player passes its full replay. Use these focused results to identify the next missing check for other paths.

| Build or route | Verified | Still needed for the route |
|---|---|---|
| [Mono injector, D3D11, OpenXR](openxr-d3d11-host.md#standalone-injector-startup) | Packaged injector startup, main camera selection, eight scripted stereo pairs and shutdown. A separate run replaced one lost session and stopped after the next loss. The [packaged color matrix](openxr-probe-loader.md#packaged-color-matrix-result-at-9ea4534) verified four render paths and four refusals | Verify recovery against external runtimes |
| [IL2CPP, D3D11, OpenXR](../diagnostics/UnityIl2CppStereo/README.md#merged-ownership-and-event-handling-on-633b462) | Cooperative player with a scripted loader, eight pairs and restored camera | Verify submission to an external runtime |
| [Hosted IL2CPP camera](../diagnostics/Il2CppHosted/validation.md#controlled-result-at-2e913cd) | A plugin added after the build observed a prebuilt headless player through camera changes and shutdown | Verify replacement in a hosted stereo game session |
| [Hosted IL2CPP, D3D11, OpenXR](../diagnostics/Il2CppHostedStereo/active.md#controlled-result-at-ca06681) | A prebuilt chart player rendered eight pairs in 11 passes with a scripted loader. Its desktop camera stayed unchanged for 480 updates. [Controller runs](../diagnostics/Il2CppHostedStereo/session.md) verified normal completion and cooperative early stop | Verify other player builds and retained APIs |
| [Mono, D3D12, Unity 2019.4.31f1](../diagnostics/UnityD3D12/README.md) | Registry lookup found v5 only. A [separate GL event run](../diagnostics/UnityV5Player/Validation.md) completed the Unity frame fence and matched all 91 pixels in each eye | Verify sustained rendering and external runtime submission |
| [D3D12, OpenVR and OpenXR](unity-d3d12-plugin.md) | Scripted v7 scheduling and CPU WARP readback | Establish the actual Unity device, queue, resource states and runtime release |

The [v5 copy check](../diagnostics/UnityV5Copy/README.md) uses a scripted registry. The [private-queue OpenXR check](unity-v5-openxr.md) extends the copy check through scripted submission. The Unity 2019 registry observation and the WARP copy check are separate experiments. A [separate Unity player](../diagnostics/UnityV5Scripted/Validation.md) at `e105951` held a scripted prediction through Unity fence 591, verified both solid-color slices and closed the session. The [camera fixture](../diagnostics/UnityV5Camera/Validation.md) at `bfd3544` then rendered three predicted pairs with six draws. Each pair matched all 8,192 pixels per eye. The original Unity fences reached 585, 590 and 596 in order. The fixture uses three distinct callback slots and scripted OpenXR dispatch. It establishes neither indefinite slot reuse nor external compositor compatibility.

## Reproduce from retained evidence

Run in the local repository with the [simulator dependencies](simulator-feedback.md). Provide one run directory and the matching extracted distribution for each observation. The example uses one run per observed pipeline.

```powershell
python -m diagnostics.compatibility_matrix `
  --stack evidence/unity-stack-c6c225d96c7041678fba1743b2ad7c97 dist/UGEVR-stack42-35c4d30 `
  --stack evidence/unity-stack-30d5c2d05dda40d2ad67a878eb595ba9 dist/UGEVR-overlay42-4dfdcc9 `
  --stack evidence/unity-stack-f6dda503113f4890b83be5ce92e6bb4f dist/UGEVR-hdrp42-9cb8073
```

The command rechecks the distribution and restored deployment, launch and stop identities, player graphics log, simulated headset and renderer probes, recorded images, restart and native reference drains. An invalid input fails the command. Missing combinations stay unverified. Use trusted local evidence. The tool reads recorded hashes for the removed player and cannot rehash its original binaries.

## Revalidate a controlled stack candidate

For [#40](https://github.com/JakeGreen2145/UGEVR/issues/40), add `--candidate candidate.yaml` to the command above or call `inventory(inputs, candidate)` with a dictionary. The original inventory stays intact. The optional `revalidation` section records the supplied candidate, an overall state and a comparison for each verified run. Use current build records for the candidate. Duplicate keys in the candidate or its package identity are rejected. Copying a historical row only tests the comparison.

The following YAML uses synthetic hashes. JSON with the same fields also works.

```yaml
backend: Mono
pipeline: Built-in
runtime: OpenVR
graphics: D3D11
unity: 2019.4.31f1
overlay: false
temporal: false
poseWait: false
playerSha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
adapterInputsSha256: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
package:
  sourceRevision: "cccccccccccccccccccccccccccccccccccccccc"
  sourceDirty: false
  manifestSha256: "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"
  payloadFiles: 26
```

Use the executable and adapter input hashes from the candidate receipt and the package identity returned by `diagnostics.run_smoke.package_identity`. Include `package.archiveSha256` when present. Its addition or removal also requires revalidation. The command validates the candidate fields but trusts their supplied values. Only the historical packages and evidence undergo replay verification.

* `controlled-replay` requires a single run matching every field. Other runs retain their own results.
* `invalidated` means every supplied run differs. Each run lists its own `changedFields`, including cell axes and individual package fields. A changed cell can invalidate reuse while the destination cell remains unverified.
* `unverified` means no runs were supplied. Use `--candidate` alone to check this case. Malformed candidates and failed replays are errors.

No state establishes an unsupported route, vendor or hardware support, or gameplay qualification. The comparison covers only the recorded stack fields. It cannot establish equality of unrecorded settings or player files.

## Observed on 18 December 2026

Six runs replayed on the Mono, OpenVR, D3D11 path with Unity 2019.4.31f1. Different runs used different packages. Each replay verified three captured stereo pairs across two generations.

| Pipeline | Package revisions | Observed behavior |
|---|---|---|
| Built-in | `35c4d30` | Scene and selected viewmodel |
| URP 7 | `7ac78bc`, `4dfdcc9` | Base camera and selected overlay |
| HDRP 7 | `0f86767`, `27516f8`, `9cb8073` | Separate cameras, temporal history and the opt-in pose wait experiment |

All six final status records reported that queued native work and GPU completion could not be acknowledged after Unity's final engine callback. The inventory retains this as `teardownDiagnostic`. Process exit, deployment restoration and graceful simulator shutdown were checked separately. Safe module unloading remains unverified.

The other 21 combinations have no qualifying observations in this set. Scripted API calls, software-device copies and installed editor files cannot qualify a runtime route. These canted stereo fixtures also cannot fill a missing [five-profile gameplay receipt](simulator-feedback.md#named-headset-gameplay) or establish vendor or physical compatibility.
