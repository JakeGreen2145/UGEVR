# OpenVR fixture timing

The existing explicit timing opt-in also emits a `UGEVR_D3D12_BUDGET` row for each warmup pair. Keep the nonce-based opt-in and report the Mono and IL2CPP routes separately.

| Field | Interpretation |
| --- | --- |
| `warmupSpacingFloorMs` | Intentional spacing policy before this pair. Zero means the warmup-spacing gate did not apply. The 1,800 ms overall warmup threshold is an eligibility condition, not a per-pair sleep. |
| `priorOutcomeToPoseCallMs` | Host wall span from observing the prior outcome to calling for the next pose. Includes the spacing floor, update-loop quantization and setup work. |
| `waitGetPosesMs` | Native QPC span around the OpenVR call. |
| `poseReturnToOutcomeMs` | Host wall span from returning from the pose wrapper to observing the submission outcome. Includes input, render scheduling, fence polling, submission and update-loop observation. |
| `compositorIndex`, `compositorSample` | Index and eligibility of a fresh historical compositor row. The row may predate this Unity pair. |
| `preSubmitGpuMs`, `compositorGpuMs`, `totalRenderGpuMs`, `compositorSubmitCpuMs` | OpenVR-reported timings for the eligible historical row. GPU fields may overlap each other or host spans. Do not sum them or attribute them to an exact Unity eye pair. |

A value of `-1` means timing was unavailable, invalid or ineligible. The existing `metrics.json` still uses focused compositor sample intervals. Compare those intervals, host budget rows and the historical GPU fields independently.
