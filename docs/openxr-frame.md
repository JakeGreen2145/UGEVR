# OpenXR frame lifecycle (#43)

Run from the repository root with Visual Studio x64 C++ tools and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenXRFrame.ps1
```

The check compiles the native controller with a scripted adapter in a temporary directory. It requires no loader, headset, Unity process or graphics device.

## Owner contract

Create one FrameLoop after beginning a session. Serialize Run and Stop on its owner thread, without reentry. Use a new nonzero generation for each replacement and increasing nonzero frame numbers. Stop is terminal between frames. The owner handles session events, handle destruction and any restart.

The adapter owns one stereo array swapchain and retains the located view pair for the predicted display time through EndFrame. WriteStereo must finish issuing work for both slices before returning, including on failure. EndFrame includes one projection layer only after a successful write and release. An empty end submits zero layers.

The [Khronos rendering specification](https://github.com/KhronosGroup/OpenXR-Docs/blob/main/specification/sources/chapters/rendering.adoc) defines frame pairing and image ownership. A skipped frame still begins and ends. XR_FRAME_DISCARDED at begin concerns the previous frame. XR_TIMEOUT_EXPIRED leaves the acquisition pending. This controller requests 1 ms per image wait and allows one cleanup retry on that same image. Scheduling can extend elapsed time. A successful retry allows release only. An unresolved wait leaves the image outstanding for teardown.

Report records raw [XrResult values](https://github.com/KhronosGroup/OpenXR-SDK/blob/main/include/openxr/openxr.h) separately for attempted calls. Inspect teardownRequired even after a recoverable-looking outcome. Session or instance loss, invalid handles and a nonrunning session suppress further frame calls. A loss-pending success still requires balancing completed operations.

## Evidence boundary

The traces check ordering, identity, refusal and cleanup. Submitted means the adapter accepted a projection. This controller is separate from the shipping bridge. Live OpenXR dispatch, session events, D3D11 copies and resource validation, asynchronous recovery and physical observations on two runtime families remain unverified. No compatibility cell gains support from this check.
