# Hidden area mesh

The Mono injector enables `Rendering.HiddenAreaMesh` by default. Set it to
`false` and restart to opt out. It uses the headset's hidden triangle mesh
only. Missing or invalid geometry, unsupported shaders, and unknown render
pass layouts leave the eye unchanged.

The OpenVR and OpenXR D3D11 hosts support the Built-in path and the injector's
explicit Unity 2019.4 URP 7 and HDRP 7 camera routes. An eye selected as the OpenVR spectator
source is left unmasked because the desktop blit can expose its corners.

## ABI and orientation

Both DLLs export `UgevrReadHiddenAreaMesh` with the signature in
[NativeFrameContract.h](../src/NativeFrameContract.h). Use eye 0 for left
and 1 for right. Pass a null buffer and zero capacity to query the vertex
count and generation. A nonzero return permits use of the result. Allocate
two floats per vertex, then read again with capacity in vertices. Discard
the result if either count or generation changed. A short buffer receives
no partial triangles. Zero vertices means no mask.

Each three consecutive XY pairs form a triangle in D3D clip space with
W = 1. The target spans (-1, -1) at bottom left to (+1, +1) at top right.
Offscreen vertices are clipped by the rasterizer. OpenVR maps (u, v) to
(2u - 1, 1 - 2v) for the bridge's inverted submission bounds.
[OpenXR mask vertices](https://registry.khronos.org/OpenXR/specs/1.1/html/xrspec.html#XR_KHR_visibility_mask)
lie on the eye's Z = -1 plane. For each axis with FOV edge tangents a and b,
the host computes 2(position - a)/(b - a) - 1 before expanding the triangle
indices. The host refreshes the affected view on a mask change event, FOV
change or session replacement, independently of the frame protocol generation.

## Rendering and verification

The [shader](../src/HiddenAreaMesh.shader) takes clip coordinates directly
and writes only near depth. Rebuild its embedded Windows bundle with
[scripts/Build-HiddenAreaShader.ps1](../scripts/Build-HiddenAreaShader.ps1)
and Unity Editor 2019.4.31f1. Regular injector builds embed the checked-in
bundle without starting Unity. If the shader is unavailable, both D3D11
hosts can stage the current mesh with `UgevrPrepareHiddenAreaD3D11` and
record the callback from `UgevrGetHiddenAreaRenderEventFunc`. Unity's render
thread creates the GPU resources and draws with no pixel shader.

Built-in command buffers live only inside the eye render scope. URP 7 and
HDRP 7 bind and clear intermediate targets after the camera begin event.
[HiddenAreaSrp.cs](../src/HiddenAreaSrp.cs) therefore records into the
pipeline's own commands before URP depth and opaque draws and immediately
after HDRP binds prepass depth. The hooks check camera and eye target
identity and are removed on drain.

The native frame and OpenXR scheduler tests exercise the exported ABI with
scripted runtimes. ManagedBoundary checks the eye scope against Unity doubles.
Actual savings depend on mask area, shader depth behavior, and subsequent
passes. Check GPU timings and visible edges on the target headset, especially
when post-processing samples neighboring pixels.
