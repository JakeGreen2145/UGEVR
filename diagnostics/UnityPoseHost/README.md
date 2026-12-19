# Controlled Unity Mono pose client (#53)

Use Windows x64, Visual C++ build tools, the Unity 2019.4.31f1 editor with
Windows standalone support, the .NET SDK with net35 reference packages,
.NET Framework 4 and Python 3. From the repository root run

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityPoseHost/Test.ps1
```

The default builds the production native bridge with the distribution
flags, builds the actual net35 UGEVR.Pose library, checks Unity compilation
and runs the same callback scenario under x64 .NET Framework. Only the
exclusive player worker should add `-RunPlayer`. The standalone Mono command
in this editor installation is x86 and cannot load the x64 bridge. The
Unity player itself checks x64 Mono at startup.

The test compiles OpenVrPoseHost, TrackingMath, CameraOffset and the SDK
registration example into the controlled assembly. It invokes the host
directly on the frame owner. UnityVRRenderBridge.dll and its openvr_api.dll
import are loaded from the private player directory. No OpenVR initialization,
game injection, service startup, device discovery or headset input is used.
The fixture supplies two synthetic 3 by 4 tracking transforms. The verifier
independently checks translation, rotation, generation and frame in each
managed callback copy.

The offline preflight also compiles the registration example and
ExternalClient into a different assembly from the shipping host source.
A test-only frame owner supplies synthetic publications. Short descriptors,
wrong versions, unsupported capabilities and wrong phase or thread declarations
must return distinct refusals with no ticket. A worker cannot register,
publish or stop the owner. The same frame then succeeds on the owner, and
explicit stop suppresses the next callback. This separate assembly check
runs on x64 .NET Framework only.

## Observation at 42f1128

The single Unity 2019.4.31f1 run under
`evidence/unity-pose-686ad91dea124f75bd1630eb9cdc2f88` built in 19.372 s,
ran in 5.832 s and exited 0. Duplicate registration and a stop inside a
callback returned Busy. The copied translation in metres and the native
callback intervals were as follows.

| Generation | Frame | Translation | Native callback ns | Outcome |
| --- | --- | --- | ---: | --- |
| 7 | 42 | 1.25, -2, -3.5 | 1757000 | Read after forced GC, borrow expired after return |
| 8 | 1 | -4, 5, 6 | 7400 | Generation change, stale generation 7 then refused |
| 8 | 2 | -4, 5, 6 | 116300 | Replacement client threw after read, host and client codes -9 |
| 9 | 1 | 1.25, -2, -3.5 | 71800 | Host closed during callback, final borrow still readable |

The failed client detached. A publish after failure and another after
shutdown triggered no callbacks. Final Stop was idempotent and new
registration returned Stopped. These intervals include managed callback
work and startup effects. They do not measure game frame performance.

- UnityVRRenderBridge.dll SHA-256 `7E49FD76F351BC963AA4FB613DA42C4E1FEEAF168F62AC88969E11A30083F0B2`
- Input and player UGEVR.Pose.dll SHA-256 `674B37D35F3E2D1D95EE2A15F1A3D2A5AC27F8F0B28C503122F1F686EA2D4072`
- Assembly-CSharp.dll SHA-256 `45775B17306F6ADDBBBCC90E42250B5C1196CA5824B966E50687483E9718C2C7`

Replay with `python -B diagnostics/UnityPoseHost/verify.py <evidence-folder>`.
The folder retains both process logs, offline stdout and stderr, run.json,
hashes.json and result.json. Replay checks the recorded hashes and callback
sequence. The temporary binaries are removed. Disposable copies with changed
generation, coordinates, failure code, detach, cleanup, exit or SDK identity
were all refused. In-process verification took about 1 ms.

This checks the managed-to-native-to-managed path with supplied data.
Live injector activation, runtime tracking, OpenXR and physical delivery
remain separate checks.
