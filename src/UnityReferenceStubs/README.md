# Unity API reference stubs

These MIT-licensed projects declare the public Unity signatures used by the
Mono injector. The compiler emits reference assemblies with no Unity
implementation. The game supplies the engine assemblies at runtime. Do not copy
these DLLs into games or release payloads.

`UnityEngine.UIModule` contains the engine-side canvas API. The injector discovers
higher-level `UnityEngine.UI` components at runtime. The UI, ImageConversion and
AnimationModule assemblies contain no compile-time API declarations because the
injector does not call them directly.

Run `scripts/Fetch-Dependencies.ps1` to prepare the pinned BepInEx and OpenVR
dependencies, then build `src/UnityVRInjector.csproj` with the .NET SDK.
For a build against a specific Unity player, pass `-p:GameManaged=<path>`.
