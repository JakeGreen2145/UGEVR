# Offline D3D11 probe loader

Build in a fresh private directory with the repository's x64 MSVC and Windows SDK tools.

```powershell
./scripts/Build-OpenXRProbeLoader.ps1 -OutputDirectory (Join-Path $env:TEMP ([guid]::NewGuid()))
./scripts/Test-OpenXRProbeLoader.ps1
```

The build leaves only `openxr_loader.dll`. Keep this scripted fixture out of distribution, game directories and system search paths. It implements only the calls used by the production D3D11 host. Use one process per run.

## Player contract

Load the DLL by absolute path and retain that module reference through the final read. Give the same absolute path to the production host. The two probe exports use C linkage and cdecl.

```cpp
int ProbeBind(ID3D11Texture2D* bootstrap);
int ProbeRead(uint64_t* submitted, uint64_t* validPairs, uint64_t* lastDisplayTime, int* failure);
```

1. Before starting the owner, call ProbeBind once with a live texture. It reads the adapter LUID without touching the immediate context or retaining the texture.
2. Use DXGI_FORMAT_R8G8B8A8_UNORM (28). Allow a tick for IDLE before READY, then SYNCHRONIZED, VISIBLE and FOCUSED on successive polls. The owner creates and reads the two-slice image on the session device. Each prediction advances 11,111,111 ns. Both views have identity rotations, x positions of -0.032 and +0.032 m, zero y and z, and symmetric 45-degree half angles.
3. Stop and verify host drain before calling ProbeRead. Both functions return 1 on API success and 0 on refusal. Require a successful read, clean host status, zero failure, positive submitted count, validPairs equal to submitted, and lastDisplayTime matching the last projected prediction. Empty ends after location count toward neither frames nor time. The first failure persists across subsequent frames.

| Failure | Meaning |
| --- | --- |
| 0 | No detected failure |
| 1 | Configuration mismatch |
| 2 | Call order, frame identity or image protocol mismatch |
| 3 | Projection metadata mismatch |
| 4 | D3D11 resource or readback error |
| 5 | Left slice pixel mismatch |
| 6 | Right slice pixel mismatch |

## Evidence and limits

Each image wait clears both slices. A projection requires one acquire, a 1 ms wait and one release, the original poses and fields of view, local space and full 256 by 256 rectangles at array indices 0 and 1. End-frame synchronously copies to staging and maps each slice respecting row pitch.

For the white 0.08 by 0.08 by 0.01 m box at Unity (0, 0, 0.4), the near face spans about 26 pixels. The check requires 576 to 784 white pixels per eye and centroids within two pixels of (138, 128) and (117, 128). A centered 21 by 21 core must be white and pixels outside a 31 by 31 box must be black. RGB thresholds are 224 and 16. Alpha is ignored.

The test builds the actual UGEVR.OpenXR.dll and feeds synthetic CPU-generated squares through its event and queue exports on WARP. Separate runs cover valid, swapped, blank-right and duplicated-left input, abandonment on tick and stop, and failure persistence. This proves the native transfer and inspection path only. Unity rendering, hardware, runtime timing and headset behavior remain untested.
