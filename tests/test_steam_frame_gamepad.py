"""Exercise the shipping Frame helper offline, from bindings to Linux input events.

Run on Linux with python3 -B -m unittest tests.test_steam_frame_gamepad -v.
Requires g++ and Linux user-space headers. No SteamVR, headset, or uinput
permissions are needed. Steam Input itself and game consumption are separate
live checks.
"""
import json
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
BINDINGS = ROOT / "scripts/steam-frame-gamepad"
FIXTURE = ROOT / "tests/native/FrameGamepad"
EVENT = struct.Struct("@llHHi")  # Linux input_event with native timeval
EV_SYN, EV_KEY, EV_ABS = 0, 1, 3
HAT_X, HAT_Y = 16, 17
# Independent consumer expectations, addressed by physical hand and control.
BUTTONS = {
    "right/a": 304, "right/b": 305, "right/x": 307, "right/y": 308,
    "left/bumper": 310, "right/bumper": 311,
    "left/view": 314, "right/menu": 315,
    "left/thumbstick": 317, "right/thumbstick": 318,
}
DPAD = {"down": (HAT_Y, 1), "up": (HAT_Y, -1), "left": (HAT_X, -1), "right": (HAT_X, 1)}


@unittest.skipUnless(sys.platform.startswith("linux") and shutil.which("g++"), "Linux g++ required")
class SteamFrameGamepad(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        work = Path(tmp.name)
        cls.exe = work / "gamepad"
        shutil.copyfile(FIXTURE / "FakeOpenVr.h", work / "openvr.h")
        subprocess.run([
            "g++", "-std=c++17", "-O2", "-Wall", "-Wextra", "-Werror", "-I", work,
            ROOT / "src/SteamFrameGamepad.cpp", FIXTURE / "PipeGamepad.cpp",
            "-Wl,--wrap=open,--wrap=open64,--wrap=ioctl,--wrap=usleep", "-o", cls.exe,
        ], check=True, timeout=60)
        manifest = json.loads((BINDINGS / "actions.json").read_text())
        binding, = manifest["default_bindings"]
        frame = json.loads((BINDINGS / binding["binding_url"]).read_text())
        if binding["controller_type"] != "frame_controller" or frame["controller_type"] != "frame_controller":
            raise AssertionError("Wrong controller binding")
        types = {a["name"]: a["type"] for a in manifest["actions"]}
        cls.controls = {}
        cls.manifest = work / "actions.txt"
        with cls.manifest.open("w") as stream:
            for source in frame["bindings"]["/actions/game"]["sources"]:
                _, user, hand, side, kind, control = source["path"].split("/")
                if (user, hand, kind) != ("user", "hand", "input"):
                    raise AssertionError("Invalid source path")
                mode = {"thumbstick": "joystick", "trigger": "trigger"}.get(control, "button")
                if mode != source["mode"]:
                    raise AssertionError("Incorrect physical control mode")
                for component, route in source["inputs"].items():
                    name = route["output"]
                    channels = {"boolean": 0, "vector1": 1, "vector2": 2}[types.pop(name)]
                    if component != ("click", "pull", "position")[channels]:
                        raise AssertionError("Binding type mismatch")
                    key = side + "/" + control + (".position" if component == "position" else "")
                    if key in cls.controls:
                        raise AssertionError("Duplicate physical control")
                    cls.controls[key] = len(cls.controls)
                    print(name, {"left": 10, "right": 20}[side], channels, file=stream)
        if types or len(cls.controls) != 18:
            raise AssertionError("Unbound or missing action")

    def play(self, *frames, created=True, ticks=None):
        """One action update per line. Capture the actual write(2) byte stream."""
        lines = []
        for mode, values in frames:
            fields = [mode]
            for control, value in values.items():
                x, y = value if isinstance(value, tuple) else (value, 0)
                fields.append(f"{self.controls[control]} {x} {y}")
            lines.append(" ".join(fields))
        result = subprocess.run([self.exe, self.manifest, "123"], input="\n".join(lines).encode(),
                                capture_output=True, timeout=5)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stderr.count(b"gamepad connected"), int(created))
        packets, changes, emitted = [], [], []
        tick = 0
        for _, _, kind, code, value in EVENT.iter_unpack(result.stdout):
            if kind == 0xffff:
                self.assertFalse(changes, "unterminated packet at poll boundary")
                tick += 1
            elif kind == EV_SYN:
                self.assertEqual((code, value), (0, 0))
                self.assertTrue(changes, "empty event packet")
                packets.append(sorted(changes))
                emitted.append(tick)
                changes = []
            else:
                changes.append((kind, code, value))
        self.assertFalse(changes, "missing SYN_REPORT")
        self.assertEqual(tick, len(frames))
        if ticks is not None:
            self.assertEqual(emitted, ticks)
        return packets

    def test_all_buttons_and_directions(self):
        cases = {path: (EV_KEY, code, 1) for path, code in BUTTONS.items()}
        cases.update({"left/dpad_" + direction: (EV_ABS, axis, value)
                      for direction, (axis, value) in DPAD.items()})
        for control, event in cases.items():
            with self.subTest(control=control):
                held = ("active", {control: 1})
                self.assertEqual(self.play(held, held, ("active", {}), ticks=[0, 2]),
                                 [[event], [(event[0], event[1], 0)]])

    def test_diagonal_and_opposing_directions(self):
        first = {"left/dpad_up": 1, "left/dpad_right": 1}
        both = {**first, "left/dpad_down": 1, "left/dpad_left": 1}
        self.assertEqual(self.play(("active", first), ("active", both), ("active", {}), ticks=[0, 1]), [
            [(EV_ABS, HAT_X, 1), (EV_ABS, HAT_Y, -1)],
            [(EV_ABS, HAT_X, 0), (EV_ABS, HAT_Y, 0)],
        ])

    def test_stick_orientation_triggers_limits_and_invalid_samples(self):
        axes = {"left/thumbstick.position": (.5, -.25), "right/thumbstick.position": (-2, 2),
                "left/trigger": .5, "right/trigger": 1.5}
        invalid = {"left/thumbstick.position": (float("nan"), .3),
                   "right/thumbstick.position": (.2, float("inf")),
                   "left/trigger": -1, "right/trigger": float("nan")}
        self.assertEqual(self.play(("active", axes), ("active", invalid), ticks=[0, 1]), [
            [(EV_ABS, index, v) for index, v in enumerate((16384, 8192, 128, -32767, -32767, 255))],
            [(EV_ABS, index, 0) for index in range(6)],
        ])

    def test_focus_binding_and_disconnect_release_then_resume(self):
        controls = {"left/dpad_down": 1, "right/a": 1, "left/trigger": 1}
        down = [(EV_KEY, 304, 1), (EV_ABS, 2, 255), (EV_ABS, HAT_Y, 1)]
        up = [(kind, code, 0) for kind, code, _ in down]
        for mode in ("dashboard", "other_game", "no_scene", "scene_error", "disconnected",
                     "inactive", "update_error", "read_error", "property_error"):
            with self.subTest(mode=mode):
                blocked = (mode, controls)
                active = ("active", controls)
                self.assertEqual(self.play(blocked, created=False), [])
                # Final release comes from process teardown with controls held.
                self.assertEqual(self.play(active, blocked, blocked, active, ticks=[0, 1, 3, 4]), [down, up, down, up])

    def test_partial_hand_loss_does_not_cancel_other_hand(self):
        controls = {"left/dpad_down": 1, "right/a": 1}
        for mode in ("lost_right", "foreign_right"):
            with self.subTest(mode=mode):
                self.assertEqual(self.play(("active", controls), (mode, controls), ("missing_left", controls)), [
                    [(EV_KEY, 304, 1), (EV_ABS, HAT_Y, 1)],
                    [(EV_KEY, 304, 0)],
                    [(EV_KEY, 304, 1), (EV_ABS, HAT_Y, 0)],
                    [(EV_KEY, 304, 0)],
                ])
