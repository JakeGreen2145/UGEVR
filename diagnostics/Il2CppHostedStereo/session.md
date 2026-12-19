# Controlled hosted chart sessions

`hosted-chart` is a Windows x64 diagnostic for the accepted d967fdd
[desktop chart](fixture.md). The normal controller launch and installation
routes continue to refuse IL2CPP. This command accepts no game executable,
alternate loader, extra arguments or physical runtime. Only the exclusive
validator runs the player after the relevant queue gates are satisfied.

## Check shared source changes offline

Before merging changes to the inputs below, run this in the candidate checkout on the primary Windows x64 desktop with Python 3.12 and .NET SDK 10.0.300. Use the retained inputs read-only.

~~~powershell
python -B diagnostics/Il2CppHostedStereo/check_identities.py `
    --cache X:\u41chart-d967fdd\cache `
    --interop X:\u41chart-d967fdd\Hosted\BepInEx\interop `
    --accepted-native X:\u41st-ca06681\Build\HostedStereo
if ($LASTEXITCODE -ne 0) { throw 'Hosted payload verification failed' }
~~~

The check prints the compiled source set and both managed SHA-256 values. It builds ordinary and [receiver](receiver.md) variants in separate temporary directories under `build` and checks each three-file payload using the controller's [existing preparation checks](../../controller/UGEVR.Controller/ChartFiles.cs). Require exit zero and both match messages. No download, player staging, plugin execution, native linking or runtime is needed.

| Input | Files |
| --- | --- |
| Copied from `src/` for both | `OpenXRStartup.cs`, `OpenXRBuiltInEyes.cs`, `OpenXRD3D11Scheduler.cs`, `OpenXRD3D11Host.cs`, `OpenXRD3D11Handoff.cs`, `OpenXRStereo.cs`, `CameraOffset.cs`, `TrackingMath.cs`, `EyeProjection.cs`, `EngineCallbacks.cs`, `CameraLifetime.cs`, `RenderActivity.cs` |
| Both variants under `adapters/Il2CppHostedStereo/` | `Plugin.cs`, `RunTick.cs`, `Completion.cs` |
| Receiver only with `CHART_RECEIVER` | `controller/UGEVR.Controller/ChartWire.cs`, `adapters/Il2CppHostedStereo/Receiver.cs`, `adapters/Il2CppHostedStereo/Desktop.cs` |
| Build inputs | [build.py](build.py) owns the source lists, three interop adaptations, compiler arguments, reference lists and generated Pins.cs. [prepare.py](../Il2CppHosted/prepare.py) checks loader.zip, ref.zip, unity.zip and the cached UnityEngine.CoreModule.dll. |
| Retained inputs | UnityEngine.CoreModule.dll and Il2Cppmscorlib.dll from the graphics chart interop directory, UGEVR.OpenXR.dll and openxr_loader.dll from the accepted native directory. Their hashes enter Pins.cs. |

An unused getter can change both binaries. Keep Mono-only members in separate partial files, as in [CameraLifetime.Calibration.cs](../../src/CameraLifetime.Calibration.cs). For a mismatch, check the SDK, retained inputs and emitted changes against the base revision. Keep the accepted hashes intact. The check does not qualify new payloads or verify newly linked native code.

## Prepare the tool and payload offline

Use the retained private inputs on the primary desktop, Python 3.12,
PowerShell and .NET SDK 10.0.300. Run from the repository root. Choose
a short, fresh absolute output path outside the evidence directories.

~~~powershell
$d = "diagnostics\Il2CppHostedStereo"
$chart = "X:\u41chart-d967fdd"
$native = "X:\u41st-ca06681\Build\HostedStereo"
$out = "X:\chart-payload-01"
$cli = "$PWD\controller\UGEVR.Controller\bin\Release\net10.0\UGEVR.Controller.dll"
dotnet build controller/UGEVR.Controller -c Release
python "$d\build.py" $out --cache "$chart\cache" --interop "$chart\Hosted\BepInEx\interop" --accepted-native $native
$payload = "$out\HostedStereo"
~~~

The accepted native host and scripted loader are pinned because relinking
in another checkout can change their bytes. The managed plugin is built
against the exact retained interop. The controller independently pins all
three payload files and the 423-entry source tree. Missing APIs, regenerated
interop or a different toolchain output must be investigated before use.
Do not update pins to make a different player pass.

~~~powershell
$env:UGEVR_TEST_CHART_SOURCE = "$chart\Hosted"
$env:UGEVR_TEST_CHART_PAYLOAD = $payload
python "$d\test_chart_cli.py"
python "$d\test_stereo.py"
dotnet run --project "$d\Offline" -c Release
~~~

The CLI tests stage a temporary copy and exercise refusal paths. The managed
checks use simulated status records and a Windows event. None launch Unity.

## One disposable session per run

Use an existing trusted local parent directory with no concurrent writers.
Keep the source, payload, and session separate. Retain the original chart and
inactive inventories. Preparation creates a private copy and a new run ID.
Both old loader logs are excluded. Directory links and hard links are refused.

~~~powershell
$s = "X:\chart-full-01"
dotnet $cli hosted-chart prepare --source "$chart\Hosted" --payload $payload --session-dir $s
dotnet $cli hosted-chart status --session-dir $s
~~~

Require prepared state and no recorded process. Preparation does not
start the player. All input hashes are checked again before launch. The
launcher owns the foreground session until the process exits and postflight
finishes. Keep its terminal open and capture its output outside the session.

### Eight-pair run

~~~powershell
dotnet $cli hosted-chart launch --session-dir $s --enable-stereo true --mode complete
dotnet $cli hosted-chart status --session-dir $s
python "$d\verify.py" "$s\player.log" "$s\Hosted\BepInEx\LogOutput.log"
~~~

Require controller and player exit 0, completed state and cleanup_complete
true. The logs must prove all eight pixel-checked pairs, tick 10 drain,
four zero destroy results, restored desktop and absent OpenVR.

### Controlled early stop

Prepare a second session with a fresh path. Save its run_id. In terminal A
run the following command after preparation.

~~~powershell
$s = "X:\chart-stop-01"
dotnet $cli hosted-chart prepare --source "$chart\Hosted" --payload $payload --session-dir $s
dotnet $cli hosted-chart launch --session-dir $s --enable-stereo true --mode early-stop
~~~

In terminal B set $cli and $s to the same paths. Check status until
ready_to_stop with process_identity matched. Send stop promptly with the
run_id returned by prepare.

~~~powershell
dotnet $cli hosted-chart status --session-dir $s
dotnet $cli hosted-chart stop --session-dir $s --expected-run-id $runId --timeout-seconds 15
dotnet $cli hosted-chart status --session-dir $s
~~~

The plugin waits only after one pair has finished and its trailing tick 3
has executed. It waits up to 80 ms per LateUpdate within the existing
320-pass limit, about 25 seconds in total. The stop event is local to the
run ID and PID. The controller verifies executable, PID and creation ticks
before signaling. Stop waits for the launching controller to verify exit and
drain. It cannot terminate a process. A missed deadline or stale identity
does not count as a stop. Require both commands to exit 0, stopped state,
cleanup_complete true, and exactly one pair with time 11111111, waiting
and stop receipts, tick 3 drained with finished 3 and outcome Skipped,
four zero destroys, submitted=1 valid=1 and final restoration.

## Evidence and limits

In both modes preserve the exact source revision, build outputs, session
chart.yaml, arguments, elapsed time, player.log and fresh BepInEx logs.
Require the inactive camera plugin, exact Linear Direct3D11 chart startup,
480 unchanged desktop updates and no runtime exceptions. The controller
allows only the loader's chainloader_typeloader.dat cache contents and two
loader logs to vary after exit. Compare originals independently before
and after. The controller's five-minute timeout leaves exit and cleanup
unconfirmed. Preserve first failure and cleanup separately and never retry
in the same session. Code 2 indicates a refused command and code 3 indicates
unavailable or failed validation. File checks assume a private directory,
not protection against a hostile concurrent writer.

## Controlled result at 644584a

The complete case took 3.47 s and produced eight pairs in 11 passes.
The controller and player exited zero. The final receipt reported
`completed`, `cleanup_complete=true` and the exited process identity.

The independently prepared early-stop case took 5.02 s, including a
1.50 s stop command. Status matched the live process and prepared run ID
before signaling. The player reported one validated pair at 11111111 ns,
the tick 3 wait and stop receipts, and a drained tick 3 with four zero
destroy results. Both commands and the player exited zero. The final
receipt reported `stopped` and `cleanup_complete=true`.

Both cases preserved 480 unchanged desktop updates and reported final
restoration and absent OpenVR. Independent checks matched the original
pristine and inactive inventories and each copy's interop. The queue
recorded both passes. No forced termination was used.

The retained roots are `X:\chart-complete-644584a` and
`X:\chart-stop-644584a`. Sibling status, command-exit and replay files
record the decisions. The following hashes bind the final receipts and logs.

| Mode | Artifact | SHA-256 |
| --- | --- | --- |
| Complete | chart.yaml | `baf25f976b751e24f4033e78926619a30578b3576ed746e2f4923482ca68f545` |
| Complete | player.log | `bc5f86ef0e46eb868fc3b6c948b024ed720a0d38931b14ac4f28bcdebe16c687` |
| Complete | BepInEx/LogOutput.log | `2ed42efd65b6241cf97f5c0eafb92854307711f10403284bef73eea4924d15a7` |
| Early stop | chart.yaml | `5a73332021796db0c998fe422ed806003e404f2e95c9ed72f240df413358ca4a` |
| Early stop | player.log | `f032f514295795dc1cb000b4a66e26bb6dd72d6dba1ced37892c8e40fbf37544` |
| Early stop | BepInEx/LogOutput.log | `ccf82530c33a4a201a52ee6984082014609c71d3c04a66e5e42211b20e458408` |
