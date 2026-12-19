# Controlled hosted chart sessions

`hosted-chart` is a Windows x64 diagnostic for the accepted d967fdd
[desktop chart](fixture.md). The normal controller launch and installation
routes continue to refuse IL2CPP. This command accepts no game executable,
alternate loader, extra arguments or physical runtime. Only the exclusive
validator runs the player after the relevant queue gates are satisfied.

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
