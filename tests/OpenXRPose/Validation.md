# Packaged OpenXR pose SDK validation

Use the Windows x64 Unity 2019.4.31f1 Mono reference directory, pinned
BepInEx 5.4.23.5 inputs, .NET 10 SDK with net35 reference packages, .NET
Framework 4, PowerShell 7 and Visual C++ tools from the development
distribution guide. Use a clean private checkout at the reviewed commit.

## Offline

Run from the repository root. No Unity execution is needed for these commands.

~~~powershell
$unity = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed\UnityEngine'
$destination = Join-Path $PWD ('build\pose-' + [guid]::NewGuid().ToString('N'))
./scripts/Package-DevelopmentDistribution.ps1 -GameManaged $unity -ReferenceBuild 2019.4.31f1 -IncludeOpenXRHost -Destination $destination
$archive = $destination + '.zip'
$sha = (Get-FileHash -LiteralPath $archive).Hash
./tests/OpenXRPose/Test.ps1 -Payload "$destination\payload" -UnityManaged $unity
./scripts/Test-OpenXRD3D11Host.ps1 -IncludeScheduler -IncludePoseSdk
./scripts/Test-OpenXRInjectorRecovery.ps1
./scripts/Test-UnityOpenXRProbe.ps1
~~~

Require the package source revision to match the reviewed SHA and source_dirty
to be false for the queued run. Preserve the archive and digest. Test.ps1 also
works without a payload by building the native SDK variant locally. With a
payload it additionally compiles the external BepInEx observer against the
packaged injector and independently built SDK. The desktop consumer checks
off, early stop, cancellation during rendering, uncertain execution and drain,
reentrant disable, failure
isolation, generation change, replacement and expired borrows. The replay
checks reject incorrect coordinates, stale generation, missing cleanup,
failed delivery and reordered events.

## Exclusive validator only

Obtain separate authorization for a single private graphical scripted run and
a positive exclusive queue claim for the exact reviewed SHA. Preserve existing
graphical and environment holds. No game, public loader, system runtime,
physical device or service change is part of this request. Use only an
isolated primary desktop with no conflicting sessions or players. Verify the
archive SHA-256 against the staged input. This run needs a D3D11 desktop
and editor graphics. Budget 120 seconds. Do not retry on failure.

~~~powershell
./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -InjectorArchive $archive -ArchiveSha256 $sha -LocalSpace change -PoseClient
~~~

The wrapper stages only the private scripted loader and packaged OpenXR route,
omits both OpenVR binaries and installs the external observer and opt-in config
in the disposable player only. The normal package contains no observer.
The editor and player timeouts are 240 and 90 seconds. Preserve the printed
evidence folder, package manifest, hash inventory, result.json, editor and
player logs and any BepInEx log. On failure retain diagnostics and verify
process cleanup before releasing the lease.

Require player exit zero and both readers to pass against the same player.log.
The existing LOCAL reader verifies eight valid stereo projections, one empty
boundary, disable drain and OpenVR absence. The SDK reader requires one
registration, then eight callbacks each immediately preceding its matching
pair among the tracked events. Generation 1 frame 2 has identity pose.
Generation 2 frames 4 through 10 have X = 0.125 metres, Y = Z = 0 and identity
rotation despite recalibration. The empty boundary has no delivery. Require
expired final borrow, successful Stop and refused registration after disable.
Check the observer, SDK, config, loader, injector, host and player fingerprints
in the receipt. Replay from the reviewed checkout using the actual exit code.

~~~powershell
./scripts/Read-UnityOpenXRLocal.ps1 -Log $log -ExitCode $exitCode -Mode change
./diagnostics/UnityOpenXR/ReadPose.ps1 -Log $log
~~~

Record the result through the queue and submit evidence for independent review.
This is a scripted standalone observation only.
