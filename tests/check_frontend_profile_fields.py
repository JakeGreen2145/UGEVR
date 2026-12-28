"""Public frontend round-trip and reset coverage using disposable profile stores."""
import ctypes
from ctypes import wintypes
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
from threading import Timer
import unittest

import yaml


BIN = Path(__file__).resolve().parents[1] / "frontend/UGEVR.Frontend/bin/Release/net10.0"
UI = BIN / "UGEVR.Frontend.exe"
CLI = BIN / "UGEVR.Controller.exe"
GAME = "steam:123"

# Independent list of persisted fields. An added descriptor must get a valid
# and invalid sample here before the exhaustive discovery assertion passes.
FIELDS = {
    "Rendering.RenderScale": ("1.25", "9"),
    "Rendering.EyeNearClipLimitMeters": ("0.12", "0.001"),
    "Rendering.Spectator": ("right-flipped", "right"),
    "Rendering.SuppressRedundantDesktopRender": ("false", "yes"),
    "Rendering.PoseCompletionWaitMs": ("12", "16"),
    "Tracking.BaseXHalfLifeMs": ("-1", "-2"),
    "Tracking.BaseYHalfLifeMs": ("125", "1.5"),
    "Tracking.BaseZHalfLifeMs": ("240", "10001"),
    "Tracking.BaseYawHalfLifeMs": ("350", "NaN"),
    "Tracking.CameraPreset1": ("1,2,3", "1,2"),
    "Tracking.CameraPreset2": ("-40,0,80", "10001,0,0"),
    "Tracking.CameraPreset3": ("0,0,20", "0,0,no"),
    "Tracking.CameraSlot": ("2", "4"),
    "Tracking.UnitsPerMeter": ("1.25", "0"),
    "Tracking.RetainGamePitchAndRoll": ("true", "yes"),
}


class ProfileFields(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(prefix="UGEVR profile fields ")
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name) / "store"
        self.env = dict(os.environ, UGEVR_FRONTEND_HOME=str(Path(directory.name) / "preferences"))
        self.where = ("--storage-root", self.root, "--game-id", GAME)
        self.game = self.root / "games" / hashlib.sha256(GAME.encode()).hexdigest()
        self.personal = self.game / "personal/config.txt"
        self.global_file = self.root / "global/config.txt"

    def call(self, *args, reply="", code=0):
        result = subprocess.run(args, input=reply, capture_output=True, text=True, env=self.env, timeout=20)
        self.assertEqual(result.returncode, code, result.stdout + result.stderr)
        return result.stdout

    def edit(self, scope, *args, **kwargs):
        return self.call(UI, "edit-profile", *self.where, "--scope", scope, *args, **kwargs)

    def persisted(self):
        return yaml.safe_load(self.call(CLI, "profile", "resolve", *self.where))

    def test_every_field_round_trips_and_refuses_invalid_replacement(self):
        listing = self.edit("personal")
        discovered = {line.split()[0] for line in listing.splitlines()
                      if line.startswith(("Rendering.", "Tracking."))}
        self.assertEqual(discovered, FIELDS.keys())
        verified = {}
        for number, (key, (valid, invalid)) in enumerate(FIELDS.items()):
            with self.subTest(setting=key):
                self.edit("personal", "--setting", key, "--value", valid, reply=f"SAVE personal {number}\n")
                verified[key.replace(".", "_")] = valid
                state = self.persisted()
                self.assertEqual({name: state[name] for name in verified}, verified)
                self.assertEqual(state["personal_revision"], str(number + 1))
                saved = self.personal.read_bytes()
                error = self.edit("personal", "--setting", key, "--value", invalid, code=2)
                self.assertIn("Profile review unconfirmed", error)
                self.assertNotIn("Type SAVE", error)
                self.assertEqual(self.personal.read_bytes(), saved)
        self.assertFalse(self.global_file.exists())

    def test_resets_reveal_shared_global_and_defaults_after_relaunch(self):
        shared = self.game / "shared"
        shared.mkdir(parents=True)
        identity = dict(schema_version="1", profile_id="9034d687-b561-4d36-b680-389e2cbb9d89", game_id=GAME)
        (shared / "profile.yaml").write_text(
            "".join(f"{key}: {json.dumps(value)}\n" for key, value in identity.items()), encoding="utf-8")
        shared_file = shared / "config.txt"
        shared_file.write_bytes(b"[Tracking]\nUnitsPerMeter=2\n")
        tilt, units, slot = "Tracking.RetainGamePitchAndRoll", "Tracking.UnitsPerMeter", "Tracking.CameraSlot"
        for scope, revision, key, value in (("global", 0, tilt, "true"), ("global", 1, units, "3"),
                                             ("personal", 0, tilt, "false"), ("personal", 1, units, "4"),
                                             ("personal", 2, slot, "2")):
            self.edit(scope, "--setting", key, "--value", value, reply=f"SAVE {scope} {revision}\n")
        self.edit("personal", "--setting", slot, "--reset", "true", reply="RESET personal 3\n")
        state = self.persisted()
        self.assertEqual((state["Tracking_CameraSlot"], state["Tracking_UnitsPerMeter"]), ("0", "4"))

        previous, global_before = self.personal.read_bytes(), self.global_file.read_bytes()
        review = self.edit("personal", "--reset", "true", reply="RESET personal 4\n", code=2)
        self.assertIn("4 (personal) to 2 (shared)", review)
        self.assertIn("false (personal) to true (global)", review)
        self.assertEqual(self.personal.read_bytes(), previous)
        self.edit("personal", "--reset", "true", reply="RESET ALL personal 4\n")
        personal_after = self.personal.read_bytes()
        self.assertEqual(self.global_file.read_bytes(), global_before)
        state = self.persisted()
        self.assertEqual((state["Tracking_UnitsPerMeter"], state["Tracking_RetainGamePitchAndRoll"]), ("2", "true"))
        self.assertEqual(state["personal_revision"], "5")
        self.edit("global", "--reset", "true", reply="RESET ALL global 2\n")
        state = self.persisted()
        self.assertEqual((state["Tracking_UnitsPerMeter"], state["Tracking_RetainGamePitchAndRoll"]), ("2", "false"))
        self.assertEqual(state["global_revision"], "3")
        self.assertEqual(self.personal.read_bytes(), personal_after)
        self.assertEqual(shared_file.read_bytes(), b"[Tracking]\nUnitsPerMeter=2\n")
        self.assertIn("Nothing written", self.edit("personal", "--reset", "true"))
        self.assertEqual(self.personal.read_bytes(), personal_after)

    def test_scope_reset_refuses_changed_fallback_during_confirmation(self):
        key = "Tracking.UnitsPerMeter"
        self.edit("personal", "--setting", key, "--value", "3", reply="SAVE personal 0\n")
        saved = self.personal.read_bytes()
        with subprocess.Popen([UI, "edit-profile", *self.where, "--scope", "personal", "--reset", "true"],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              text=True, env=self.env) as prompt:
            timer = Timer(20, prompt.kill)
            timer.start()
            try:
                for line in prompt.stdout:
                    if line.startswith("Type RESET ALL"):
                        break
                else:
                    self.fail("Missing scope reset confirmation")
                self.edit("global", "--setting", key, "--value", "2", reply="SAVE global 0\n")
                output, _ = prompt.communicate("RESET ALL personal 1\n", timeout=15)
                self.assertEqual(prompt.returncode, 2, output)
                self.assertIn("Profile changed during review", output)
            finally:
                timer.cancel()
                if prompt.poll() is None:
                    prompt.kill()
        self.assertEqual(self.personal.read_bytes(), saved)

    @unittest.skipUnless(os.name == "nt", "requires Windows file sharing")
    def test_scope_reset_refuses_a_competing_fallback_writer(self):
        key = "Tracking.UnitsPerMeter"
        self.edit("global", "--setting", key, "--value", "2", reply="SAVE global 0\n")
        self.edit("personal", "--setting", key, "--value", "3", reply="SAVE personal 0\n")
        saved = self.personal.read_bytes()
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        open_file = kernel.CreateFileW
        open_file.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                              wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
        open_file.restype = wintypes.HANDLE
        kernel.CloseHandle.argtypes = [wintypes.HANDLE]
        lock = self.global_file.with_name("config.txt.lock")
        handle = open_file(str(lock), 0xC0000000, 0, None, 3, 0x80, None)
        if handle == ctypes.c_void_p(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            blocked = self.edit("personal", "--reset", "true", reply="RESET ALL personal 1\n", code=2)
            self.assertIn("Type RESET ALL", blocked)
            self.assertIn("Profile review unconfirmed", blocked)
            self.assertEqual(self.personal.read_bytes(), saved)
        finally:
            kernel.CloseHandle(handle)
        self.edit("global", "--setting", key, "--value", "4", reply="SAVE global 1\n")
        reset = self.edit("personal", "--reset", "true", reply="RESET ALL personal 1\n")
        self.assertIn("3 (personal) to 4 (global)", reset)
        self.assertEqual(self.persisted()["Tracking_UnitsPerMeter"], "4")


if __name__ == "__main__":
    unittest.main()
