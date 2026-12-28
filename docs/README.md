# UGEVR developer guide

Start with the subsystem you want to inspect. The [project overview](../README.md) explains what has run in games. The [glossary](../GLOSSARY.md) defines the terms used in the design notes.

## Browse open work

[Rendering and runtimes](https://github.com/JakeGreen2145/UGEVR/labels/area%3Arendering) &middot; [Input and tracking](https://github.com/JakeGreen2145/UGEVR/labels/area%3Ainput) &middot; [Modding and SDK](https://github.com/JakeGreen2145/UGEVR/labels/area%3Amodding) &middot; [Desktop and profiles](https://github.com/JakeGreen2145/UGEVR/labels/area%3Adesktop) &middot; [Testing and release](https://github.com/JakeGreen2145/UGEVR/labels/area%3Avalidation) &middot; [Post-v1 ideas](https://github.com/JakeGreen2145/UGEVR/labels/post-v1)

## Follow a frame

1. [The controller](session-controller.md) inspects the player and prepares the session. [Deployment](session-deployment.md) tracks which files the session can restore.
2. [The injector](../src/Injector.cs) selects a game camera and applies tracking and per-eye projections. Read the [frame contract](native-frame-contract.md) alongside [the native bridge](../src/RenderBridge.cpp) for the order of pose requests, submissions and cleanup.
3. For Direct3D 12, follow [Unity device access](unity-d3d12-adapter.md), [copy and fence handling](d3d12-transfer.md), then [OpenVR submission](openvr-d3d12-submission.md) or [OpenXR frame ownership](openxr-d3d12-frame.md). The [OpenVR design note](adr/0006-openvr-d3d12-association-and-retirement.md) explains what a successful submission proves.
4. For IL2CPP, start with the [runtime checks](il2cpp-admission.md) and [direct engine calls](adr/0001-direct-il2cpp-icall-bridge.md). The [Ori](../diagnostics/OriLoaderProbe/README.md) and [PowerWash](../diagnostics/PowerWashLoaderProbe/README.md) experiments record the limits of two retail integrations.

## Adapt a game

| Task | Starting point | Example or limitation |
| --- | --- | --- |
| Inspect objects at runtime | [Camera snapshot and object selection](object-authoring.md) | The snapshot covers the selected camera and its descendants. [Component lookup example](../sdk/examples/component-lookup/README.md) |
| Change a camera or attach an object | [Authoring operations](authoring-operations.md) and [visual attachments](visual-attachment.md) | [Controlled attachment player](../diagnostics/UnityAttachment/README.md) |
| Read tracking and actions | [Pose SDK](../sdk/README.md), [managed bindings](../sdk/managed/README.md) and [action SDK](../sdk/examples/actions/README.md) | [Native extension example](../sdk/examples/native-extension/README.md) |
| Write a Lua client | [Offline setup](../sdk/lua/Offline.md), [settings](../sdk/lua/Settings.md) and [injector host](../sdk/lua/Injector.md) | [Follow a hand pose](../sdk/examples/lua-hand/README.md) |
| Configure controls | [Gameplay input](gameplay-input.md) and [OpenXR actions](openxr-actions.md) | [Controller bindings](openxr-binding-resolver.md) |
| Save and share settings | [Profiles](profiles.md), [application](profile-application.md) and [ZIP packages](profile-packages.md) | [UEVR conversion](uevr-profile-conversion.md) currently transfers only the resolution multiplier. |

## Build and test

- [Contributing](../CONTRIBUTING.md) covers the fast offline checks. The [contributor build](contributor-build.md) and [private release candidate](release-candidate.md) describe building without a commercial game.
- For a game you own, read [player inspection](installed-player-inspection.md), [development packaging](development-distribution.md), [console controls](console-frontend.md) and [save isolation](simulator-feedback.md#named-headset-gameplay) before running it.
- [Software status](software-status.md) summarizes results. [Rendering compatibility](compatibility-matrix.md) explains the test matrix. [Physical testing](physical-probes.md) has separate requirements.
- The [roadmap](https://github.com/JakeGreen2145/UGEVR/issues/24), [149-target index](wayfinder/spec-coverage.md) and [feature audit](software-coverage.md) connect the design to evidence and open work. [Architecture decisions](adr/) explain individual tradeoffs.
