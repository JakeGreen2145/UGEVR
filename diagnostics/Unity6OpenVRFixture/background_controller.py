"""Supervisor-side transport for the private D3D12 OpenVR Background worker."""
from contextlib import ExitStack
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
import os
from pathlib import Path
import secrets
import struct
import tempfile

from .compact_compound import file_bytes
from .observer_handoff import PACKET, _locked_image
from .verify_association import OBSERVER_REPLY as REPLY, PROCESSES, _submit, observation, observer_eye_layout, valid_hex
from .verify_geometry import _fields, verify


COMMAND = struct.Struct("<4Q32s32s")
EMPTY = bytes(32)
# Terminal worker codes from ObserverHandoff.cpp. No failure code is a mirror reply.
CAPTURE_EXIT_REASONS = {
    10: "score-refused",
    11: "poll-refused",
    12: "gpu-custody-unresolved",
    13: "poll-timed-out",
    14: "mirror-close-failed",
    15: "eye-write-failed",
    16: "unexpected-sentinel-eyes",
    17: "reply-write-failed",
}


def broker_settings(settings, nonce):
    driver = settings["driver_unityvrtest"]
    if not valid_hex(nonce, 64) or "brokerSessionNonce" in driver:
        raise ValueError("expected fresh private broker settings")
    if driver.get("privatePoseCommand") is not True:
        raise ValueError("association requires the private pose command")
    return dict(settings, driver_unityvrtest=dict(driver, brokerSessionNonce=nonce, simulateHands=True))


def without_broker_nonce(settings):
    driver = dict(settings["driver_unityvrtest"])
    driver.pop("brokerSessionNonce", None)
    return dict(settings, driver_unityvrtest=driver)


def write_new(path, data):
    # Readers see either no record or the complete original. Never replace one.
    fd, temporary = tempfile.mkstemp(dir=path.parent, prefix=path.name + ".")
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        if os.name == "nt":
            os.rename(temporary, path)  # Windows refuses to replace an existing destination.
        else:
            os.link(temporary, path)
    finally:
        Path(temporary).unlink(missing_ok=True)


def write_json(path, record):
    write_new(path, json.dumps(record, separators=(",", ":"), allow_nan=False).encode("ascii"))


class BackgroundController:
    def __init__(self, win, output, config, broker_nonce):
        self.win, self.output, self.config = win, output, config
        self.broker_nonce = broker_nonce
        self.resources = ExitStack()
        self.child = None
        self.send = self.receive = None
        self.eye_staging = None
        self.pending_eyes = []
        self.processes = {}
        self.phase = "arm"
        self.frame = 65
        self.pipe_failure = None
        self.key = self.request = self.present = None

    def _stage_eye_handles(self):
        staging = self.output / "observer-staging"
        staging.mkdir()
        self.eye_staging = staging
        handles = []
        for eye in ("left", "right"):
            path = staging / (eye + ".rgba")
            handles.append(self.resources.enter_context(path.open("xb", buffering=0)))
            self.pending_eyes.append(path)
        return handles

    def start(self, client_job, runtime_job, scene, scene_pid, broker, broker_pid, compositor, compositor_pid,
              loader, loader_sha):
        from msvcrt import get_osfhandle

        self.get_osfhandle = get_osfhandle
        self.kernel = c.WinDLL("kernel32", use_last_error=True)
        self.kernel.CloseHandle.argtypes = (w.HANDLE,)
        self.kernel.CloseHandle.restype = w.BOOL
        self.kernel.GetCurrentProcess.restype = w.HANDLE
        self.kernel.DuplicateHandle.argtypes = (w.HANDLE, w.HANDLE, w.HANDLE, c.POINTER(w.HANDLE),
                                                w.DWORD, w.BOOL, w.DWORD)
        self.kernel.DuplicateHandle.restype = w.BOOL
        self.kernel.PeekNamedPipe.argtypes = (w.HANDLE, w.LPVOID, w.DWORD, w.LPVOID, c.POINTER(w.DWORD), w.LPVOID)
        self.kernel.PeekNamedPipe.restype = w.BOOL

        exe = self.config["exe"]
        self.resources.enter_context(_locked_image(exe, self.config["sha256"], self.kernel))
        pinned_loader = self.resources.enter_context(_locked_image(loader, loader_sha, self.kernel))
        eye_handles = self._stage_eye_handles()
        pipe_in, self.send = (self.resources.enter_context(os.fdopen(fd, mode, buffering=0))
                              for fd, mode in zip(os.pipe(), ("rb", "wb")))
        self.receive, pipe_out = (self.resources.enter_context(os.fdopen(fd, mode, buffering=0))
                                  for fd, mode in zip(os.pipe(), ("rb", "wb")))
        process = self.kernel.GetCurrentProcess()
        with ExitStack() as launch_handles:
            def inherit(handle, access=0):
                duplicate = w.HANDLE()
                if not self.kernel.DuplicateHandle(process, handle, process, c.byref(duplicate),
                                                   access, True, 0 if access else 2):
                    raise c.WinError(c.get_last_error())
                launch_handles.callback(self.kernel.CloseHandle, duplicate)
                return duplicate.value

            inherited = (inherit(client_job, 4), inherit(runtime_job, 4), inherit(get_osfhandle(pipe_in.fileno())),
                         inherit(get_osfhandle(pipe_out.fileno())), inherit(scene, 0x101000), inherit(broker, 0x101000),
                         inherit(get_osfhandle(pinned_loader.fileno())))
            eye_pipes = tuple(inherit(get_osfhandle(stream.fileno())) for stream in eye_handles)
            self.child, observer_pid = self.win.launch(client_job, [
                str(exe), "--background-handoff", *map(str, inherited), str(loader),
                self.win.query_image(scene), self.win.query_image(broker), *map(str, eye_pipes),
            ], exe.parent, inherited=inherited + eye_pipes)
        for stream in eye_handles:
            stream.close()
        pipe_in.close()
        pipe_out.close()
        if not self.win.is_in_job(self.child, client_job) or Path(self.win.query_image(self.child)) != exe:
            raise ValueError("Background worker Job/image changed")
        originals = (("scene", scene, scene_pid), ("observer", self.child, observer_pid),
                     ("broker", broker, broker_pid), ("compositor", compositor, compositor_pid))
        self.processes = {name: dict(pid=pid, processCreated=self.win.query_creation_filetime(handle))
                          for name, handle, pid in originals}
        identities = [self.processes[name][field] for name in PROCESSES for field in ("pid", "processCreated")]
        self._send(PACKET.pack(1, *identities, int(self.config["adapterLuid"], 16),
                               secrets.token_bytes(32), bytes.fromhex(self.broker_nonce), bytes.fromhex(loader_sha)))

    def _send(self, data):
        if self.send.write(data) != len(data):
            raise ValueError("incomplete Background handoff")

    def _command(self, action, digest=EMPTY):
        self._send(COMMAND.pack(action, *self.key, digest, bytes.fromhex(self.request["nonce"])))

    def _ack(self, name):
        write_new(self.output / (name + ".txt"), b"ok\n")

    def _reply(self):
        available = w.DWORD()
        if not self.kernel.PeekNamedPipe(self.get_osfhandle(self.receive.fileno()), None, 0, None,
                                         c.byref(available), None):
            # The pipe can close before Windows signals the original process.
            self.pipe_failure = (self.phase, self.frame)
            raise ValueError("Background reply pipe closed")
        if available.value < REPLY.size:
            return None
        data = self.receive.read(REPLY.size)
        if not data or len(data) != REPLY.size or REPLY.unpack_from(data)[0] != 1:
            raise ValueError("Background refused or held custody")
        return data

    def _exit_record(self, phase, frame):
        code = w.DWORD()
        if not self.win.GetExitCodeProcess(self.child, c.byref(code)):
            raise ValueError("original Background worker exit code unavailable")
        return dict(**self.processes["observer"], phase=phase, frame=frame, exitCode=code.value,
                    reason=CAPTURE_EXIT_REASONS.get(code.value, "unclassified-worker-exit"))

    def collect_pipe_failure(self, wait_ms):
        if self.pipe_failure is None:
            return
        try:
            if self.win.WaitForSingleObject(self.child, wait_ms) != 0:
                return
            record = self._exit_record(*self.pipe_failure)
            write_json(self.output / "background-refusal.json", dict(record, failure="Background reply pipe closed"))
            self.pipe_failure = None
        except (OSError, ValueError):
            # Preserve the pipe refusal and keep the handle for terminal reconciliation.
            pass

    def _require_worker_running(self):
        state = self.win.WaitForSingleObject(self.child, 0)
        if state == 258:
            return
        if state != 0:
            raise ValueError("original Background worker liveness unavailable")
        record = self._exit_record(self.phase, self.frame)
        message = ("original Background worker exited early: phase={phase} frame={frame} "
                   "exit={exitCode} {reason}").format(**record)
        try:
            write_json(self.output / "background-refusal.json", record)
        except OSError as error:
            raise ValueError(message + "; could not persist Background refusal") from error
        raise ValueError(message)

    def step(self):
        if self.phase == "closed":
            return
        if self.phase == "shutdown":
            wait = self.win.WaitForSingleObject(self.child, 0)
            if wait == 258:
                return
            code = w.DWORD()
            if wait != 0 or not self.win.GetExitCodeProcess(self.child, c.byref(code)) or code.value != 0:
                raise ValueError("original Background shutdown failed")
            self._ack("observer-closed")
            self.phase = "closed"
            return
        self._require_worker_running()
        if self.phase == "arm":
            path = self.output / f"observer-arm-{self.frame}.txt"
            if not path.is_file():
                return
            raw = file_bytes(path, 100)
            self.key = tuple(int(x) for x in raw.decode("ascii").split())
            if (len(self.key) != 3 or not 1 <= self.key[0] <= 254 or self.key[1] != self.frame or
                    self.key[2] != 1 or raw != (" ".join(map(str, self.key)) + "\n").encode("ascii")):
                raise ValueError("invalid original Scene arm request")
            self.request = dict(self.processes, nonce=secrets.token_hex(32),
                                brokerNonceSha256=hashlib.sha256(bytes.fromhex(self.broker_nonce)).hexdigest(),
                                adapterLuid=self.config["adapterLuid"])
            self._command(1)
            self.phase = "armed"
        elif self.phase == "armed":
            if self._reply() is not None:
                self._ack(f"observer-armed-{self.frame}")
                self.phase = "ready"
        elif self.phase == "ready":
            ready = self.output / f"observer-ready-{self.frame}.txt"
            if not ready.is_file():
                return
            if file_bytes(ready, 3) != b"ok\n":
                raise ValueError("bad original Scene presentation signal")
            submit = self.output / ("submit.json" if self.frame == 65 else "sentinel-4.json")
            raw = file_bytes(submit, 4096)
            _submit(json.loads(raw, object_pairs_hook=_fields), self.processes["scene"], *self.key)
            self.request["submitSha256"] = hashlib.sha256(raw).hexdigest()
            self._command(2, bytes.fromhex(self.request["submitSha256"]))
            self.phase = "present"
        elif self.phase == "present":
            data = self._reply()
            if data is None:
                return
            self.present = observation(data, self.processes, self.key, self.request["submitSha256"])
            prefix = "" if self.frame == 65 else "sentinel-"
            write_new(self.output / (prefix + "native-observer.bin"), data)
            original = self.output / (prefix + "present.json")
            write_json(original, self.present)
            write_json(self.output / (prefix + "association-handoff.json"), self.request)
            write_json(self.output / (prefix + "binding.json"),
                       dict(handoff=self.request, presentSha256=hashlib.sha256(original.read_bytes()).hexdigest()))
            if self.frame == 65:
                self._publish_scored(data)
                self._ack("observer-complete-65")
                self.frame, self.phase = 69, "arm"
            else:
                self.phase = "shutdown"
                self._command(3)
                self.send.close()

    def _publish_scored(self, data):
        layout = observer_eye_layout(data)
        pixels = layout["width"] * layout["height"] * 4
        if len(self.pending_eyes) != 2:
            raise ValueError("missing original independent eye files")
        mirror_root = self.output / "mirrors"
        if any(mirror_root.iterdir()):
            raise ValueError("mirror output directory already contains evidence")
        for eye, original in zip(("left", "right"), self.pending_eyes):
            raw = file_bytes(original, pixels)
            if len(raw) != pixels or hashlib.sha256(raw).hexdigest() != layout["eyes"][eye]:
                raise ValueError("independent eye bytes differ from native receipt")
        for eye, original in zip(("left", "right"), self.pending_eyes):
            os.rename(original, mirror_root / (eye + ".rgba"))
        key, witness = self.present["key"], self.present["observer"]
        capture = dict(layout, key=key, **self.processes["scene"], storage="RGBA8",
                       afterCopies=witness["afterCopies"], afterRead=witness["afterRead"])
        reference = dict(self.config["projection"], key=key)
        write_json(self.output / "capture.json", capture)
        write_json(self.output / "reference.json", reference)
        def digest(name):
            return hashlib.sha256(file_bytes(self.output / name, 4096)).hexdigest()

        verify(self.output, digest("capture.json"), digest("reference.json"), self.request["submitSha256"],
               digest("present.json"), require_hud=True, eye_root=mirror_root)
        write_json(mirror_root / "scene.json", dict(
            key, width=layout["width"], height=layout["height"],
            leftFormat=layout["formats"]["left"], rightFormat=layout["formats"]["right"], **self.processes["scene"],
            priorPresent=witness["priorPresent"], afterCopies=witness["afterCopies"], afterRead=witness["afterRead"],
            openingQpc=witness["openingQpc"], closingQpc=witness["closingQpc"], qpcFrequency=witness["qpcFrequency"],
            independentAssociation=False, consumerRetired=False))

    def cancel(self):
        if self.phase == "closed":
            return
        if self.send is not None and not self.send.closed:
            self.send.close()
        self.phase = "cancelled"

    def close(self):
        self.cancel()
        exited = self.child is None or self.win.WaitForSingleObject(self.child, 0) == 0
        if exited and self.child is not None:
            self.collect_pipe_failure(0)
            self.win.CloseHandle(self.child)
        self.resources.close()
        if exited:
            for path in self.pending_eyes:
                if path.is_file() and path.stat().st_size == 0:
                    path.unlink()
            if self.eye_staging is not None and not any(self.eye_staging.iterdir()):
                self.eye_staging.rmdir()
                self.eye_staging = None
