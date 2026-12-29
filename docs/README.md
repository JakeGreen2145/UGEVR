# UGEVR developer guide

For a first launch, see the [Windows and Linux desktop guide](user-guide.md). For code changes, start with the [architecture diagram and ownership guide](architecture.md). The [project overview](../README.md) explains what has run in games. The [glossary](../GLOSSARY.md) defines the terms used in the design notes.

## Browse open work

[Rendering and runtimes](https://github.com/JakeGreen2145/UGEVR/labels/area%3Arendering) &middot; [Input and tracking](https://github.com/JakeGreen2145/UGEVR/labels/area%3Ainput) &middot; [Modding and SDK](https://github.com/JakeGreen2145/UGEVR/labels/area%3Amodding) &middot; [Desktop and profiles](https://github.com/JakeGreen2145/UGEVR/labels/area%3Adesktop) &middot; [Testing and release](https://github.com/JakeGreen2145/UGEVR/labels/area%3Avalidation) &middot; [Post-v1 ideas](https://github.com/JakeGreen2145/UGEVR/labels/post-v1)

## Follow a frame

1. [The controller](session-controller.md) inspects the player and prepares the session. [SessionRoute](../src/OpenXRStartup.cs) checks runtime-specific options before startup. Controller previews and the injector share depth and scaling checks. The controller and frontend use [SessionStatus](../controller/UGEVR.Controller/Protocol.cs) to distinguish a fresh heartbeat, an owned session and the first stereo submission. [Deployment](session-deployment.md) tracks which files the session can restore.
2. [Unity callbacks](../src/Injector.Runtime.cs) enter the [session lifetime](../src/EngineCallbacks.cs) shared by OpenVR, OpenXR D3D11 and V5. Stopping blocks new work immediately. A callback already drawing an eye restores the camera before teardown. OpenVR can resume a suspended activation with a fresh epoch. Standalone OpenXR retains the native owner until drain completes.
3. The [stereo executor](../src/StereoFrameExecutor.cs) runs both eyes and checks ownership before advancing. Implement camera-specific work in [OpenVR eyes](../src/Injector.OpenVREyes.cs) or [predicted eyes](../src/OpenXRPredictedCamera.cs). The [SRP coordinator](../src/SrpCoordinatorRuntimeHost.cs) delegates culling and shadow reuse to [one pair owner](../src/SrpStereoReuse.cs).
4. Follow the [OpenVR frame contract](native-frame-contract.md) into the [native bridge](../src/RenderBridge.cpp). For OpenXR, start with [session resources](../src/OpenXRSession.h) and [stereo submission](../src/OpenXRStereoFrame.h). Direct3D 12 needs [copy and fence retirement](d3d12-transfer.md) before resource reuse. See also [OpenVR submission](openvr-d3d12-submission.md) and [OpenXR frame ownership](openxr-d3d12-frame.md).
5. For IL2CPP, check [runtime eligibility](installed-player-inspection.md#engine-adapter-preflight) first. The [stereo host](../src/Il2CppStereoRuntimeHost.cpp) owns pooled targets and GPU leases. The [coordinator](../src/Il2CppStereoCoordinator.cpp) restores the camera even on partial draws. The [direct engine API](adr/0001-direct-il2cpp-icall-bridge.md) uses the same managed stereo executor for caller-owned targets. Native pooled frames check the camera and both GPU targets before each eye and after camera restoration. A failed frame still needs retirement if either draw was attempted.

## Adapt a game

| Task | Starting point | Example or limitation |
| --- | --- | --- |
| Inspect objects at runtime | [Camera snapshot and object selection](object-authoring.md) | The snapshot covers the selected camera and its descendants. [Component lookup example](../sdk/examples/component-lookup/README.md) |
| Change a camera or attach an object | [Authoring operations](authoring-operations.md) and [visual attachments](visual-attachment.md) | Only objects in the selected hierarchy are addressable. |
| Read tracking and actions | [Pose SDK](../sdk/README.md), [managed bindings](../sdk/managed/README.md) and [action SDK](../sdk/examples/actions/README.md) | [Native extension example](../sdk/examples/native-extension/README.md) |
| Write a Lua client | [Offline setup](../sdk/lua/Offline.md), [settings](../sdk/lua/Settings.md) and [injector host](../sdk/lua/Injector.md) | [Follow a hand pose](../sdk/examples/lua-hand/README.md) |
| Configure controls | [Gameplay input](gameplay-input.md) and [OpenXR actions](openxr-actions.md) | [Controller bindings](openxr-binding-resolver.md) |
| Save and share settings | [Profiles](profiles.md), [application](profile-application.md) and [ZIP packages](profile-packages.md) | [UEVR conversion](uevr-profile-conversion.md) currently transfers only the resolution multiplier. |

## Build and test

- Start with [offline checks](../CONTRIBUTING.md) or [build the Windows binaries](contributor-build.md) without a game.
- For Linux desktop and SteamOS / Steam Frame launches under Proton, see [Linux and Steam Proton runtime layer](linux-proton.md) and [Steam Frame standalone preview](steam-frame.md).
- For a game you own, read [player inspection](installed-player-inspection.md), [development packaging](development-distribution.md) and [console controls](console-frontend.md). Use disposable saves.
- Check [test results and limitations](software-status.md), [architecture decisions](adr/) and the [roadmap](https://github.com/JakeGreen2145/UGEVR/issues/24).
