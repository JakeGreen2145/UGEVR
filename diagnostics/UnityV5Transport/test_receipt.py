import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "UnityV5Player"))
import observe


def sample():
    lines = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    for i in range(1, 50):
        n = min(i, 48)
        end = int(i == 49)
        identity = f"1,{n},{123456789 + (n-1)*11111111},42,1"
        prefix = "pass draws=96 restored=1" if end else "pair"
        suffix = "" if end else " managed=" + identity
        lines.append(f"UGEVR_TRANSPORT {prefix} issuer=12 boot=24 render=24 marker={24*end} callbacks={n} "
                     f"before={n} submitted={n+1} completed={n+1} private=1 matched=8192,8192 "
                     f"native={identity} verified={n} closed={end}{suffix}")
    return "\n".join(lines)


class Checks(unittest.TestCase):
    def test_drift(self):
        log = sample()
        self.assertEqual(len(observe.verify(log, transport=True)["frames"]), 48)
        for old, new in [("callbacks=48", "callbacks=1"), ("render=24", "render=25"),
                         ("before=12", "before=11"), ("matched=8192", "matched=8191"),
                         ("private=1", "private=0"), ("verified=47", "verified=46"),
                         ("restored=1", "restored=0"), ("draws=96", "draws=6"),
                         ("marker=24", "marker=0"), ("closed=1", "closed=0"),
                         ("managed=1,4", "managed=1,3"), ("completed=3", "completed=2")]:
            with self.subTest(old=old), self.assertRaises(ValueError):
                observe.verify(log.replace(old, new, 1), transport=True)
        with self.assertRaises(ValueError):
            observe.verify(log, camera=True)

    def test_order(self):
        lines = sample().splitlines()
        for replacement in [[], [lines[7]], [lines[6], lines[6]], [lines[7], lines[6]]]:
            with self.assertRaises(ValueError):
                observe.verify("\n".join(lines[:6] + replacement + lines[7:]), transport=True)

    def test_replay(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            editor = root / "editor.exe"
            editor.write_bytes(b"editor")
            files = {}
            for name in (*observe.SOURCES, observe.TRANSPORT, "Packages/manifest.json",
                         "ProjectSettings/ProjectVersion.txt", "Assets/V5RenderTransport.cs",
                         *["Assets/" + s + ".cs" for s in observe.CAMERA_SOURCES]):
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                folder = observe.HERE.parents[1] / "src"
                if name in observe.SOURCES:
                    folder = observe.HERE.parent / ("UnityV5Transport" if name == observe.SOURCES[0] else "UnityV5Camera")
                path.write_bytes((folder / path.name).read_bytes() if name.endswith(".cs") else b"input")
                files[name] = observe.digest(path)
            sha = observe.save(root / "preflight.json", dict(editor=observe.VERSION, probe="v5-transport",
                editorHash=observe.digest(editor), editorPath=str(editor), inputs=files, submitted=False))

            def run(args, cwd, timeout):
                log = Path(args[-1])
                if log.name == "editor.log":
                    for name in (observe.EXE, "UnityPlayer.dll", "UnityV5PlayerProbe_Data/Managed/Assembly-CSharp.dll",
                                 "UnityV5PlayerProbe_Data/Plugins/x86_64/UgevrV5Transport.dll"):
                        path = root / "Player" / name
                        path.parent.mkdir(parents=True, exist_ok=True)
                        path.write_bytes(b"input")
                    log.write_text("editor")
                else:
                    log.write_text(sample())
                return type("Result", (), dict(returncode=0))

            with patch("subprocess.run", side_effect=run):
                observe.observe(root, sha, editor)
            self.assertEqual(observe.replay(root, sha)["status"], "passed")
            (root / "Player/UGEVRV5TRANSPORT.dll").write_bytes(b"shadow")
            with self.assertRaises(ValueError):
                observe.replay(root, sha)


class WarpOptics(unittest.TestCase):
    def test_predicted_eyes(self):
        prepare = Path(__file__).resolve().parents[1] / "UnityV5Player/Prepare.ps1"
        with TemporaryDirectory() as parent:
            root = Path(parent) / "transport"
            build = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                    str(prepare), "-Root", str(root), "-Transport", "-CheckWarp"],
                                   capture_output=True, text=True, timeout=240)
            self.assertEqual(build.returncode, 0, build.stdout + build.stderr)
            self.assertIn("PASS host-only DLL imports and exports", build.stdout)
            self.assertEqual(build.stdout.count("PASS WARP "), 20)
            for mode, expected in (("optics", "48 pairs, six poses, 8192 pixels per eye"),
                                   ("focus", "focus 48 pairs, skipped 3-4, resumed 5, restored and drained"),
                                   ("optics-flat", "uncanted pair refused and drained"),
                                   ("optics-swap", "swapped pair refused and drained")):
                with self.subTest(mode=mode):
                    run = subprocess.run([str(root / "ManagedChecks.exe"), mode], cwd=root,
                                         capture_output=True, text=True, timeout=30)
                    self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
                    self.assertIn("PASS WARP optics " + expected, run.stdout.splitlines())


if __name__ == "__main__":
    unittest.main(defaultTest="Checks")
