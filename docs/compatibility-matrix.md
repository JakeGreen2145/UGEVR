# Controlled rendering compatibility

[Issue #44](https://github.com/JakeGreen2145/UGEVR/issues/44) covers 24 combinations of two scripting backends, three rendering pipelines, two VR runtimes and two graphics APIs. The offline inventory records only observations from packaged Unity stack players. Each observation retains its own Unity version, player and adapter hashes, package identity, stack options and run ID. A successful replay establishes evidence for that controlled build only.

## Reproduce from retained evidence

Run in the local repository with the [simulator dependencies](simulator-feedback.md). Provide one run directory and the matching extracted distribution for each observation. The example uses one run per observed pipeline.

```powershell
python -m diagnostics.compatibility_matrix `
  --stack evidence/unity-stack-c6c225d96c7041678fba1743b2ad7c97 dist/UGEVR-stack42-35c4d30 `
  --stack evidence/unity-stack-30d5c2d05dda40d2ad67a878eb595ba9 dist/UGEVR-overlay42-4dfdcc9 `
  --stack evidence/unity-stack-f6dda503113f4890b83be5ce92e6bb4f dist/UGEVR-hdrp42-9cb8073
```

The command rechecks the distribution and restored deployment, launch and stop identities, player graphics log, simulated headset and renderer probes, recorded images, restart and native reference drains. An invalid input fails the command. Missing combinations stay unverified. Use trusted local evidence. The tool reads recorded hashes for the removed player and cannot rehash its original binaries.

## Observed on 18 December 2026

Six runs replayed on the Mono, OpenVR, D3D11 path with Unity 2019.4.31f1. Different runs used different packages. Each replay verified three captured stereo pairs across two generations.

| Pipeline | Package revisions | Observed behavior |
|---|---|---|
| Built-in | `35c4d30` | Scene and selected viewmodel |
| URP 7 | `7ac78bc`, `4dfdcc9` | Base camera and selected overlay |
| HDRP 7 | `0f86767`, `27516f8`, `9cb8073` | Separate cameras, temporal history and the opt-in pose wait experiment |

All six final status records reported that queued native work and GPU completion could not be acknowledged after Unity's final engine callback. The inventory retains this as `teardownDiagnostic`. Process exit, deployment restoration and graceful simulator shutdown were checked separately. Safe module unloading remains unverified.

The other 21 combinations have no qualifying observations in this set. Scripted API calls, software-device copies and installed editor files cannot qualify a runtime route. These canted stereo fixtures also cannot fill a missing [five-profile gameplay receipt](simulator-feedback.md#named-headset-gameplay) or establish vendor or physical compatibility.
