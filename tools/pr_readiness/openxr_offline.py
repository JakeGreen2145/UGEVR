"""Protected worker helper for independently reviewed, unprivileged checkouts."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile


# No caller arguments reach PowerShell. In particular the default probe mode
# compiles references and runs the refusal contract, never -RunPlayer.
CHECKS = {
    "d3d11-frame-warp": ("Test-OpenXRD3D11Frame", (
        b"PASS OpenXR scripted dispatch + D3D11 WARP: projection, readback, refusal and recovery",)),
    "d3d11-scheduler-warp": ("Test-OpenXRD3D11Scheduler", (
        b"Scheduler passed with delayed commands, scripted host and CPU WARP.",)),
    "probe-color-report": ("Test-UnityOpenXRColorReport", (
        b"Color report passed all eight cases and rejection controls.",)),
    "d3d12-session-warp": ("Test-OpenXRD3D12Session", (
        b"PASS OpenXR D3D12 instance and session: scripted dispatch, WARP stereo, restart and deferred cleanup",)),
    "depth-evidence": ("Test-UnityMatchedDepthEvidence", (b"Matched depth evidence controls passed.",)),
    "depth-warp": ("Test-OpenXRDepth", (b"OpenXR matched D24 stereo passed through the packaged host on CPU WARP.",
                                        b"cascade", b"color-fault", b"session-fault")),
    "probe-compile": ("Test-UnityOpenXRProbe", (b"Editor and player references compiled. No Unity execution.",)),
    "probe-loader": ("Test-OpenXRProbeLoader", (b"valid: submitted=",)),
    "probe-report": ("Test-UnityOpenXRProbeReport", (b"Probe report passed projection, timing, exit, cleanup and first-failure checks.",)),
}

ACTION_CHECKS = (
    ("scripts/Test-OpenXRActionHost.ps1", (), (b"recipient", b"pairs", b"syncs", b"admissions", b"cancellations", b"removals")),
    ("scripts/Test-OpenXRActions.ps1", (), (b"PASS actions ",)),
    ("scripts/Test-OpenXRBuiltInEyes.ps1", (), (b"OpenXR Built-in eye producer checks passed",)),
    ("scripts/Test-OpenXRD3D11Host.ps1", ("-IncludeScheduler", "-IncludePoseSdk"),
     (b"OpenXR D3D11 managed host passed", b"Scheduler passed")),
    ("scripts/Test-OpenXRInjectorRecovery.ps1", (), (b"OpenXR standalone injector recovery checks passed",)),
    ("tests/OpenXRPose/Test.ps1", (), (b"OpenXR pose SDK passed ",)),
)

REFUSED_HEADSET_CHECKS = (
    ("scripts/Test-RefusedHeadset.ps1",
     (b"PASS owned boots, Steam and private browser ancestry, verified aliases, client refusals and graceful-only shutdown",)),
    ("scripts/Test-BootOwnership.ps1",
     (b"PASS single-use token, pre-quit receipt, durable refusal, secret exclusion and no overwrite",)),
    ("scripts/Test-SmokeShutdown.ps1",
     (b"PASS offline smoke shutdown routes",
      b"PASS profiles badpin: Profile staging pin mismatch, startup calls=0",
      b"PASS profiles nopin: An independently staged profile input digest is required, startup calls=0",
      b"PASS opted-in startup and teardown: zero sweeps, no stamp, unchanged capture and settings",
      b"PASS unrelated opted-in control: simulated sweep wrote stamp and capture sentinel")),
    ("scripts/Test-SteamVRDriverInventory.ps1", (b"PASS private server inventory and refusal cases",)),
    ("scripts/Test-BootBitmapIsolation.ps1",
     (b"PASS 20 scoped boot cases: no startup/teardown lookup, launch or stamp; opted-in sweep positive control passed",
      b"PASS inherited process environment restored")),
    ("diagnostics/RecenterPanelValidation/Test-Preflight.ps1",
     (b"PASS simulator admission controls", b"PASS bounded static simulator pose command",
      b"PASS durable pose recovery and changed bytes/identity refusal",
      b"PASS cosmetic persistence, private driver disables and policy change refusals")),
)


def run_check(script, flags, markers, *, shell_flags=()):
    shell = shutil.which("powershell.exe")
    if not shell or not Path(shell).is_absolute() or Path(shell).resolve().is_relative_to(Path.cwd()):
        raise ValueError("missing or checkout-local PowerShell")
    output = subprocess.check_output(
        [shell, "-NoProfile", "-NonInteractive", *shell_flags, "-File", script, *flags],
        stdin=subprocess.DEVNULL, stderr=subprocess.STDOUT)
    lines = output.splitlines()
    if not all(any(line.startswith(marker) for line in lines) for marker in markers):
        raise ValueError("missing offline contract output")
    return output


def v5_copy_warp():
    copy = b"PASS v5 DLL: deferred worker, stereo WARP bytes on second queue, cancellation, reset, quarantine"
    linked = [b"PASS v5 DLL to private OpenXR WARP queue: stereo bytes, identity, retirement, reset, "
              + mode + b" quarantine" for mode in (b"zero", b"max", b"removed")]
    # Older branches expose only the single-sample export.
    if b"V5Resolve4x" in Path("diagnostics/UnityV5Copy/Copy.h").read_bytes():
        linked.insert(0, b"PASS 4x RGBA8 resolve through private OpenXR WARP queue, guards, retirement and reset")
    outputs = []
    for suite, expected in (("UnityV5Copy", [copy]), ("UnityV5OpenXR", linked)):
        data = run_check(f"diagnostics/{suite}/Test.ps1", (), expected,
                         shell_flags=("-ExecutionPolicy", "Bypass"))
        if [line for line in data.splitlines() if line.startswith(b"PASS ")] != expected:
            raise ValueError("unexpected V5 WARP results")
        outputs.append(data)
    return b"\n".join(outputs)


def local_input_offline():
    folder = "diagnostics/UnityLocalInput/"
    with tempfile.TemporaryDirectory(prefix="uli-") as scratch:
        project = Path(scratch) / "p"
        args = ("-Project", str(project))
        run_check(folder + "Prepare.ps1", args, ())
        run_check(folder + "Compile-Offline.ps1", args, ())
        for target in ("Player", "Editor"):
            assemblies = ["UnityEngine.UI", "Unity.InputSystem", "LocalInputFixture"]
            if target == "Editor":
                assemblies.append("LocalInputEditor")
            for assembly in assemblies:
                dll = project / "OfflineCompile" / target / (assembly + ".dll")
                if not dll.is_file() or not dll.stat().st_size:
                    raise ValueError("missing local input reference build")
        return run_check(folder + "Test-Prepare.ps1", ("-Scratch", str(Path(scratch) / "t")),
                         (b"Preparation checks passed: cache replacement isolated, unpinned archive refused, "
                          b"UIElements pinned, NUnit suite omitted.",))


def srp_d3d12_bridge_offline():
    expected = [
        b"PASS SRP stereo 91/91 and both original retirements",
        b"PASS SRP left-eye abort and original Unity fence",
        b"PASS SRP queue identity refusal and retained custody",
        b"PASS SRP fence identity refusal and retained custody",
        b"PASS SRP reset identity refusal and retained custody",
        b"PASS SRP issuer refusal",
        b"PASS SRP native and managed references. Package assets and exact hashes recorded.",
    ]
    managed = b"PASS synthetic SRP admission, input fallback, ordered pairs, invalidation and retirement"
    with tempfile.TemporaryDirectory(prefix="srp-bridge-") as scratch:
        root = Path(scratch) / "package"
        package = run_check("scripts/Prepare-UnitySrpD3D12.ps1", ("-Root", str(root)), expected)
        if [line for line in package.splitlines() if line.startswith(b"PASS ")] != expected:
            raise ValueError("unexpected SRP bridge WARP results")
        manifest = json.loads((root / "srp-d3d12-package.json").read_text(encoding="ascii"))
        assets = {"Assets/Plugins/x86_64/UgevrSrpD3D12.dll",
                  "Assets/RetainedApi.cs", "Assets/SrpCapture.cs", "Assets/SrpD3D12.cs"}
        actual = {p.relative_to(root).as_posix() for p in (root / "Assets").rglob("*") if p.is_file()}
        if (manifest["unity"] != "6000.0.64f1" or manifest["pipeline"] != "URP"
                or set(manifest["assets"]) != assets or actual != assets):
            raise ValueError("unexpected SRP bridge package inventory")
        for path in assets:
            if hashlib.sha256((root / path).read_bytes()).hexdigest() != manifest["assets"][path]:
                raise ValueError(f"SRP bridge asset pin mismatch: {path}")
        dotnet = shutil.which("dotnet.exe")
        if not dotnet or not Path(dotnet).is_absolute() or Path(dotnet).resolve().is_relative_to(Path.cwd()):
            raise ValueError("missing or checkout-local .NET SDK")
        controls = subprocess.check_output(
            [dotnet, "run", "--project", "tests/Il2CppSrp", "-c", "Release",
             "-p:NuGetAudit=false", "--disable-build-servers", "--artifacts-path", str(Path(scratch) / "managed")],
            stdin=subprocess.DEVNULL, stderr=subprocess.STDOUT,
            env=dict(os.environ, MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false",
                     DOTNET_CLI_USE_MSBUILD_SERVER="0"))
        if [line for line in controls.splitlines() if line.startswith(b"PASS ")] != [managed]:
            raise ValueError("unexpected managed SRP control results")
        # The prepare script's PowerShell header map has no stable JSON key order.
        inventory = json.dumps(manifest, sort_keys=True, separators=(",", ":")).encode("ascii")
        receipt = f"SRP package inventory SHA256 {hashlib.sha256(inventory).hexdigest()}\n".encode("ascii")
        return b"\n".join((package, controls, receipt))


def run(name):
    if name == "srp-d3d12-bridge-offline":
        return srp_d3d12_bridge_offline()
    if name == "local-input-offline":
        return local_input_offline()
    if name == "sleep-eyes-offline":
        return run_check("diagnostics/UnityOpenXR/Sleep/TestSleepEyes.ps1", (), (
            b"PASS sleep eye callbacks, wake gap, exact targets, drain and 11 refusals",
            b"PASS sleep eye receipt bounds, identity and chronology",
        ))
    if name == "tracked-rig-offline":
        output = run_check("diagnostics/UnityTrackedRig/Test.ps1", (), (
            b"Unity component and additive scene coroutine compiled (reference only).",
            b"Cooperative host passed on 2.",
            b"Cooperative host passed on 10.",
            b"REFERENCE ONLY rig driver and editor compiled.",
            b"Rig replay controls passed.",
        ))
        lines = output.splitlines()
        lifecycle = [
            b"generation=7 callbacks=3 staleReset=Expired reset=2 movement=verified",
            b"destroyed=right remaining=unchanged disconnect=Ok",
            b"retired=expired replacement=unchanged",
            b"generation=8 callbacks=2 stalePublish=Expired staleReset=Expired staleStop=Expired",
            b"disabled=expired stop=Ok",
        ]
        if [line for line in lines if line in lifecycle] != lifecycle * 2:
            raise ValueError("incomplete tracked rig lifecycle")
        counts = re.findall(rb"(?m)^Ran ([0-9]+) tests in ", output)
        if (len(counts) != 1 or int(counts[0]) < 3
                or lines[-2:] != [b"OK", b"Rig replay controls passed."]):
            raise ValueError("incomplete tracked rig replay")
        return output
    if name == "mono-dial-offline":
        # The player controls call the base reference suite before compiling the driver.
        return run_check("diagnostics/UnityMonoDialPlayer/Test.ps1", (), (
            b"REFERENCE ONLY Mono component and unsupported branches compiled.",
            b"SIMULATED Mono flow passed: opt-in, fresh approval, stale refusal and unload lifetime",
            b"REFERENCE ONLY Mono driver and editor compiled.",
            b"SIMULATED opt-in and driver cleanup passed.",
            b"Mono dial replay controls passed.",
        ))
    if name == "il2cpp-dial-offline":
        output = run_check("diagnostics/UnityIl2CppDial/Test.ps1", (), (
            b"REFERENCE ONLY player and editor sources compiled.",
            b"PRELINK reference types, dial signatures and linker declarations passed",
            b"SIMULATED metadata and matching unload, destruction, same-ID replacement passed",
        ), shell_flags=("-ExecutionPolicy", "Bypass"))
        counts = re.findall(rb"(?m)^Ran ([0-9]+) tests in ", output)
        if len(counts) != 1 or int(counts[0]) < 3 or output.strip().splitlines()[-1] != b"OK":
            raise ValueError("incomplete dial replay controls")
        return output
    if name == "v5-shared-warp":
        expected = [b"PASS refused stale and drained", b"PASS refused unconfirmed and drained",
                    b"PASS V5 shared WARP stereo 1048576/1048576 retired"]
        data = run_check("diagnostics/UnityV5Shared/Test.ps1", (), expected,
                         shell_flags=("-ExecutionPolicy", "Bypass"))
        if [line for line in data.splitlines() if line.startswith(b"PASS ")] != expected:
            raise ValueError("unexpected shared transfer results")
        return data
    if name == "virtual-display-warp":
        return run_check("diagnostics/SteamXRVirtualDisplay/Test.ps1", ("-Warp",), (
            b"PASS staging object code present, stand-in imports only kernel and CRT",
            b"PASS private virtual display callbacks, single copy, timing and 19 refusal paths",
            b"PASS synthetic frame 48 of 48, missing submission and swapped eyes refused",
            b"PASS WARP padded=0 mapped pitch=",
            b"PASS WARP padded=1 mapped pitch=",
            b"PASS overwrite read back before Take, pending/stale reuse, foreign token/LUID and failed retirement refused",
            b"PASS #563 synthetic 48-row trace, client frame 7 / present 1200, "
            b"wrong adapter, missing selected key and swapped WARP eyes refused",
        ))
    if name == "v5-copy-warp":
        return v5_copy_warp()
    if name == "actions-offline":
        host = run_check(*ACTION_CHECKS[0])
        folder = Path("diagnostics/UnityOpenXR")
        if any((folder / name).is_file() for name in
               ("BuildLocalActionObserver.ps1", "LocalActionObserver.cs", "ReadLocalActions.ps1")):
            lines = host.splitlines()
            if (b"PASS independent local component compile against the managed injector and Unity references" not in lines
                    or b"PASS local component stereo, isolation, cancellation and receipt controls" not in lines):
                raise ValueError("missing local action observer coverage")
        jitter = ("WestConfirmObserver.cs", "ReadWestConfirmHost.ps1")
        if any((folder / name).is_file() for name in jitter):
            expected = []
            for profile in (b"1", b"2"):
                expected.extend((
                    b"PASS West/Confirm jitter, cancellation and reconnect profile=" + profile + b" receipts=17",
                    b"JITTER_HOST drained pairs=22 events=17 peer=0",
                    b"OPENXR_ACTION native syncs=23 poses=92 spaces=4",
                ))
            prefixes = (b"PASS West/Confirm jitter,", b"JITTER_HOST drained", b"OPENXR_ACTION native syncs=23 ")
            if [line for line in host.splitlines() if line.startswith(prefixes)] != expected:
                raise ValueError("missing or unexpected West/Confirm profile evidence")
        binding_files = ("Bindings/Program.cs", "Bindings/Selection.csproj", "SelectBindings.ps1", "ReadBindings.ps1")
        if any((folder / name).is_file() for name in binding_files):
            if b"PASS game-bound action suggestions and sticky cancellation" not in host.splitlines():
                raise ValueError("missing game binding coverage")
        return b"\n".join([host] + [run_check(*check) for check in ACTION_CHECKS[1:]])
    if name == "refused-headset-offline":
        return b"\n".join(run_check(script, (), markers, shell_flags=("-ExecutionPolicy", "Bypass"))
                          for script, markers in REFUSED_HEADSET_CHECKS)
    script, markers = CHECKS[name]
    if name == "probe-loader" and Path("tests/native/OpenXRDepthProbe.h").is_file():
        markers += tuple(b"depth-" + case + b": valid=" for case in
                         (b"valid", b"float", b"refused", b"swapped", b"forward", b"expired"))
    if name == "probe-loader" and Path("diagnostics/UnityOpenXR/OpenXRScaleProbe.cs").is_file():
        markers += (b"depth-scale-valid: valid=8 ", b"depth-scale-identity: valid=0 ",
                    b"depth-scale-baked: valid=0 ", b"depth-scale-no-skip: valid=8 ")
    return run_check(f"scripts/{script}.ps1", (), markers)


if __name__ == "__main__":
    name, = sys.argv[1:]
    sys.stdout.buffer.write(run(name))
