# SteamVR OpenXR input preflight

The desktop SteamVR installation contains a Valve-signed loader candidate
reported as version 1.1.62.0. Its x64 manifest points to
`bin\vrclient_x64.dll`. The comparison archive used for the controlled color
matrix contains both injector binaries and passes the static package checks.
The repository's `unityvrtest` driver built with the local x64 tools.

| Input | Observed identity |
| --- | --- |
| Loader SHA256 | `6e3d17b5ae139b964612accfDC1a188fc8823539f8ba0de2bc6693206dfa8ae3c` |
| Loader signer thumbprint | `ECFF2F423B725E9F2C3BAEAAB28A13BE6A2FBCBF` |
| Manifest SHA256 | `10469bd078bff1b81e106de79d7fad3b4803a7a540997c59e576daece70a1f984` |
| Runtime client SHA256 | `d38e5417712412336e63205569811fd36af87a57b07e8a2882019c4beb738b67` |
| Comparison archive SHA256 | `8c7acf58a04b9b42239e25304cb3b82de5698d7654ff95190474001d77379ce9` |

Review loader provenance separately before authorizing use. Authenticode
identifies the Valve publisher. The version and signature alone do not
establish the loader source revision.

## Static verification

Build the diagnostic driver with `diagnostics/test-hmd-driver/build.ps1`.
Supply a separately reviewed JSON pin file with `loaderSigner` and a
`sha256` object containing `archive`, `manifest`, `loader`, `client`,
`server`, `monitor`, `compositor`, `driver`, `driverManifest` and
`driverSettings`. Pin the compiled driver for the exact worktree used for
validation. Its build embeds the worktree's pose-file path.

```powershell
./scripts/Test-SteamVROpenXRInputs.ps1 -RuntimeRoot $steamVR -Archive $zip -Pins $reviewedPins
```

The checker emits the resolved inputs and verified hashes as JSON. Keep that
receipt with the candidate inputs for a subsequent isolation review.

## Isolation gate

`Use-IsolatedTestHeadset.ps1` supplies a private driver registry and
configuration through `VR_PATHREG_OVERRIDE`, `VR_CONFIG_PATH`,
`VR_LOG_PATH` and `VR_OVERRIDE`, with `unityvrtest` as the forced driver.
The corresponding stop script verifies process provenance and simulator
serial before shutdown. Its OpenVR procedure does not establish that the
SteamVR OpenXR client uses those same process-local paths when it initializes.
The current test driver manifest also declares wildcard HMD presence.
Static verification cannot attest which drivers a brokered runtime would
activate. Do not execute the packaged OpenXR player on this basis.

The next prerequisite is an explicitly authorized, isolated runtime
bootstrap that establishes the exact server PID, private config and log
paths, loaded drivers and simulator serial before any player test. Require
proof that the runtime can stay bound to that server for the full run, with
no system registration changes or physical driver discovery. The proposed
player environment would select the pinned manifest via child-only
`XR_RUNTIME_JSON` and pass the absolute verified loader via `-ugevrOpenXR`.
There is no scripted fallback.

Once that gate is established, record successful projection submissions,
independent stereo pixel observations where the runtime exposes them, and
separate player and simulator cleanup. A successful submission establishes
the OpenXR layer result. Physical output requires separate evidence.
