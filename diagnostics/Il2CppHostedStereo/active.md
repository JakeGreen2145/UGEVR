# Hosted stereo validation

Use only the accepted [desktop chart](fixture.md) and its generated interop.
Keep the original project, pristine player and inactive evidence read-only.
This is a controlled BepInEx plugin with the scripted OpenXR loader. It does
not support arbitrary players, physical runtimes, OpenVR or late attachment.

## Retention boundary

The earlier camera fixture at 2e913cd produced a CoreModule with no public
parameterless CommandBuffer constructor. Its Dispose(bool) and SceneManager
event add/remove wrappers throw. Its Camera.Render, Camera.CopyFrom and
Graphics.ExecuteCommandBuffer bindings use generated delegates. Compiling
the hosted scheduler against this CoreModule fails at new CommandBuffer().

Offline inspection of the d967fdd chart's generated CoreModule instead
found native invocation wrappers for construction and disposal, scene event
registration and removal, Camera.Render, Camera.CopyFrom, ResetCullingMatrix,
ResetWorldToCameraMatrix, Texture.GetNativeTexturePtr, and both scheduler
calls below. The camera pre-render field has generated get/set accessors.

- CommandBuffer.IssuePluginEventAndData(IntPtr, Int32, IntPtr)
- Graphics.ExecuteCommandBuffer(CommandBuffer)

These retained declarations still require live validation. The chart explicitly
preserves the types in its link.xml. A successful run would not establish
equivalent retention in another build.

## Compile after the inactive run

Use the same pinned dependency cache and Windows x64 tools as the
[hosted camera build](../Il2CppHosted/validation.md). Run from the repo root.
Set $chart to the accepted project directory and $out to a fresh directory
outside it. Use the generated references from this exact player.

~~~powershell
$d = "diagnostics\Il2CppHostedStereo"
dotnet run --project "$d\Offline" -c Release
python "$d\test_stereo.py"
python "$d\build.py" $out --cache "$chart\cache" --interop "$chart\Hosted\BepInEx\interop"
~~~

Without --interop the build uses pinned compile references for offline
checks only. The plugin checks both interop hashes and both native binary
hashes against its compiled pins. Keep Pins.cs, compiler output, source
revision, plugin hashes and all interop hashes with the run. The build copies
production C# files privately. Three checked substitutions adapt IL2CPP
callback conversion, paired scene subscriptions and command-buffer disposal.
The production eye rendering, scheduler ordering, tracking math, native host
and scripted loader are unchanged. The default scripted loader exposes only
DXGI_FORMAT_R8G8B8A8_UNORM (28) and rejects any other swapchain format.

## Exclusive controlled run

1. Make a new private copy of the accepted Hosted directory, including
   BepInEx/interop. Keep the existing camera plugin. Exclude prior logs.
   Copy the complete $out/HostedStereo directory into BepInEx/plugins as a
   new child. Require exactly Ugevr.HostedStereo.dll, UGEVR.OpenXR.dll and
   openxr_loader.dll in that child. Verify copied player and interop hashes.
2. Use the [fixture player arguments](fixture.md) and a fresh absolute log.
   Leave UGEVR_HOSTED_PLAYER unset. Set UGEVR_HOSTED_STEREO only in the
   child environment to the absolute HostedCamera.exe path in the new copy.
   Use that executable's directory as its working directory. Require exit 0
   within five minutes. Retain fresh Unity and BepInEx logs, process identity,
   arguments, timestamps, exit receipt and post-run hashes. Reject changed
   player or interop inputs. No loader replacement or retry in place.
3. Run the following with the two fresh paths. The script checks log content.
   Process outcome and input identity are separate acceptance conditions.

~~~powershell
python "$d\verify.py" $unityLog $bepInExLog
~~~

Require the camera plugin's sole inactive event, the exact Linear D3D11
desktop start and 480 unchanged updates, eight ordered predictions and eight
valid stereo pixel pairs. Each pump temporarily moves the chart square for
the scripted per-eye pixel oracle and restores its position in finally.
The eye renderer uses a private camera. The plugin checks the desktop and
active texture after pumping. Require no OpenVR module at route checks or
completion, drain tick 10, four successful destroy results and a final
restoration receipt. The component is retired after drain. Native module
references remain resident until process exit. If drain is uncertain, retain
resources and record the failure. Preserve the first divergence and cleanup
outcome separately.

Normal stop waits for the eighth submission (finished frame 9) and its
separate trailing prediction (tick 10) within the 320-pass limit. Drain
then abandons frame 10. After an earlier failure the cleanup line records
the actual host state and destroy results, even when fewer frames ran.
An absent destroy result is recorded as -2147483648. No early failure
qualifies as a successful stereo run.
