# Inspect IL2CPP rendering declarations

Use the [admission inspector](il2cpp-admission.md#compare-shipped-declarations)
with `--manifests` to identify packages that may affect rendering. Compare
files from the same build. Record missing manifests as unknown.
## What the manifests declare

Compare `ScriptingAssemblies.json` with
`RuntimeInitializeOnLoads.json` in each matching data directory.
Count each startup record, including repeated assembly names.
A match means that the record's `assemblyName` plus `.dll` appears exactly
in the assembly list. A mismatch does not establish stripping.

The selected names are `Unity.RenderPipelines.Core.Runtime`,
`Unity.RenderPipelines.HighDefinition.Runtime`,
`Unity.RenderPipelines.Universal.Runtime`, `Unity.XR.Management` and
`Unity.XR.OpenXR`. A zero means the assembly is listed without a matching
startup record. Generic modules such as `UnityEngine.XRModule` and
`UnityEngine.VRModule` do not establish an active XR session.

## What to verify separately

Confirm the active render pipeline, graphics API and color space from
matching build settings. Check the camera ownership and XR runtime before
choosing a renderer. A missing package name cannot exclude a custom
pipeline. A declared startup callback does not prove execution. Use
matching interop wrappers and generated code to investigate method bodies.
