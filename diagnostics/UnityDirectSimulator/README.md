# Direct software OpenXR fixture

This opt-in Unity 2019.4.31f1 Mono Built-in D3D11 player exercises the private v3 software simulator. It negotiates the exact x64 runtime DLL directly. The regular OpenXR loader and game startup paths are unchanged.

The Unity render callback owns the D3D11 immediate context, OpenXR instance and session, and simulator window. The fixture projects two world-space fiducials through the located eye poses and FOV. It paints separate typed BGRA8 GPU eye textures, submits both slices of one OpenXR color swapchain, and consumes the simulator's complete BGRA8 presentation using the original session, display time, swapchain and acquired image index. The fixture checks eye and frame colors, marker centroids and signed near/far disparity. It also verifies that a stale time cannot consume a presented frame, a size query preserves it, and the consumed receipt cannot be replayed.

The fixture runs five projections per generation. It requests exit, drains session events, destroys the swapchain, space, session and instance, and requires the runtime graph to be empty before starting the second generation on the same thread and module. It retains numeric evidence in the player log. The complete backbuffer remains in memory.

'Prepare.ps1' stages source and compiles the plugin in a fresh X: project. The packaged build and player require separate authority. Bind the exact runtime and package, fresh local-only simulator configuration, X-only writable roots, original private process Job, and the terminal cleanup and loaded-module evidence in the launch envelope. A held or refused fixture yields no qualification. Evidence is specific to this direct software runtime and its preview.
