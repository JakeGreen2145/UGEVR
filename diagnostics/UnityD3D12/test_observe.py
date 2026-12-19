import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

import observe

LOG = """Initialize engine version: 2019.4.31f1 (bd5abf232a62)
Version: Direct3D 12.0 [level 12.1]
UGEVR_REGISTRY unity=2019.4.31f1 renderer=D3D12 v5=1 v6=0 v7=0 queue=unobserved states=unobserved submit=no
"""


class RegistryTests(unittest.TestCase):
    def test_masks(self):
        for mask in range(8):
            log = LOG.replace("v5=1 v6=0 v7=0", f"v5={mask&1} v6={mask>>1&1} v7={mask>>2&1}")
            result = observe.verify(log, 0)
            self.assertEqual(result["mask"], mask)
            self.assertFalse(result["submitted"])
            self.assertIsNone(result["queue"])
            self.assertIsNone(result["eyeStates"])

    def test_faults(self):
        for text in (LOG.replace("Direct3D 12", "Direct3D 11"), LOG.replace("bd5abf232a62", "other"),
                     LOG.replace("v7=0", "v7=2"), LOG.replace("submit=no", "submit=yes"),
                     LOG.replace("queue=unobserved", "queue=known"), LOG + LOG.splitlines()[-1],
                     LOG + "NullReferenceException: failed", LOG.replace("UGEVR_REGISTRY", "SIMULATED")):
            with self.assertRaises(ValueError):
                observe.verify(text, 0)
        with self.assertRaises(ValueError):
            observe.verify(LOG, 1)

    def test_plugin_drift(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            for name in [observe.EXE, "UnityPlayer.dll", "UnityRegistryProbe_Data/Managed/Assembly-CSharp.dll",
                         "UnityRegistryProbe_Data/Plugins/x86_64/UgevrRegistry.dll"]:
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(name)
            plugin = observe.digest(path)
            observe.inventory(root, plugin)
            path.write_text("different")
            with self.assertRaises(ValueError):
                observe.inventory(root, plugin)


if __name__ == "__main__":
    unittest.main()
