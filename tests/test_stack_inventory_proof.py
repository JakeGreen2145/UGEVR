import hashlib
import json
from pathlib import Path
import shutil
import tempfile
import unittest

from diagnostics.stack_inventory_proof import PROOF, verify
from diagnostics.stack_inventory_producer import publish


@unittest.skipUnless(shutil.which("powershell.exe"), "Requires Windows PowerShell")
class StackInventoryProof(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        root = Path(work.name).resolve()
        self.base = root / ("unity-stack-" + "a"*32)
        self.base.mkdir()
        self.private = root / ("openvr-" + "b"*32)
        config = self.private / "config"
        config.mkdir(parents=True)
        self.log = self.private / "logs" / "vrserver.txt"
        self.log.parent.mkdir()
        exe = str(root / self.base.name / "Player" / "Stack.exe")
        self.launch = dict(run_id="client", process_id="123", executable=exe)
        self.launch_bytes = json.dumps(self.launch).encode()
        self.stop = dict(ServerLog=str(self.log))
        self.prefix = "Fri Dec 18 2026 22:09:47.967 [Info] - "
        self.proof = dict(schema=1, run_id=self.base.name, profile="canted", session=self.private.name,
                          server_pid=9208, config=str(config), runtime=r"C:\SteamVR",
                          driver=r"C:\fixture\driver\bin\win64\driver_unityvrtest.dll",
                          server_log=str(self.log), client_run_id="client", player_pid=123,
                          launch_sha256=hashlib.sha256(self.launch_bytes).hexdigest())
        self.records = [
            f"vrserver 2.19.7 startup with PID=9208, config={config}, runtime={self.proof['runtime']}, arch=win64",
            "Driver 'unityvrtest' started activation of tracked device with serial number "
            "'unityvr-diagnostic-simulated-hmd-001'",
            "Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from " + self.proof["driver"],
            "Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001",
            f"AppInfoManager.ProcessConnected BEGIN 123 {exe} 1 system.generated.stack.exe",
            "[vrserver] Graceful exit",
        ]
        (self.base / "start.log").write_text(
            f"Isolated OpenVR settings for this shell and its children in {self.private}\n", encoding="utf-16")

    def retain(self, lines):
        data = "".join(self.prefix + line + "\n" for line in lines).encode()
        self.log.write_bytes(data)
        self.proof["server_log_sha256"] = hashlib.sha256(data).hexdigest()
        self.write_proof()

    def write_proof(self):
        (self.base / PROOF).write_text(json.dumps(self.proof), encoding="utf-8")

    def verify(self):
        return verify(self.base, self.launch, self.launch_bytes, self.stop)

    def test_complete_exact_log_qualifies(self):
        self.retain(self.records)
        self.assertTrue(self.verify()[0])

    def test_publish_only_after_matching_full_proof(self):
        self.retain(self.records)
        (self.base / PROOF).unlink()
        (self.base / "launch.yaml").write_bytes(self.launch_bytes)
        (self.base / "session").mkdir()
        (self.base / "session" / "receipt.yaml").write_bytes(self.launch_bytes)
        (self.base / "result.json").write_text(json.dumps(dict(run=self.base.name, restored=True)))
        (self.base / "shutdown.json").write_text(json.dumps(dict(self.stop, GracefulExit=True)))
        fields = {key: val for key, val in self.proof.items()
                  if key not in ("schema", "client_run_id", "player_pid", "launch_sha256")}
        completed = self.base / "stack-completed-inventory.json"
        completed.write_text(json.dumps(dict(driverIsolation=dict(fields, server_log_sha256="f"*64))))
        with self.assertRaisesRegex(ValueError, "digest"):
            publish(self.base)
        self.assertFalse((self.base / PROOF).exists())
        completed.write_text(json.dumps(dict(driverIsolation=fields)))
        publish(self.base)
        self.assertTrue(self.verify()[0])
        with self.assertRaises(FileExistsError):
            publish(self.base)

    def test_mixed_and_incomplete_logs_refused(self):
        mixed = self.records[:4] + [self.records[2].replace("unityvrtest", "SlimeVR")] + self.records[4:]
        for lines in (mixed, self.records[:-1]):
            with self.subTest(lines=len(lines)):
                self.retain(lines)
                self.assertFalse(self.verify()[0])

    def test_absent_swapped_ambiguous_and_changed_proof(self):
        self.assertFalse(self.verify()[0])
        self.retain(self.records)
        self.proof["launch_sha256"] = "0"*64
        self.write_proof()
        self.assertFalse(self.verify()[0])
        self.proof["launch_sha256"] = hashlib.sha256(self.launch_bytes).hexdigest()
        self.retain(self.records[:5] + self.records[4:5] + self.records[5:])
        self.assertFalse(self.verify()[0])
        self.retain(self.records)
        self.log.write_bytes(self.log.read_bytes() + b"edited\n")
        self.assertFalse(self.verify()[0])
        self.retain(self.records)
        self.stop["ServerLog"] += ".different"
        self.assertFalse(self.verify()[0])


if __name__ == "__main__":
    unittest.main()
