import unittest

import build
from verify import verify


class Stereo(unittest.TestCase):
    def test_build_local_bindings(self):
        def source(name):
            return (build.ROOT / "src" / (name + ".cs")).read_text(encoding="utf-8-sig")

        for name in build.SOURCES:
            original = source(name)
            adapted = build.project(name, original)
            if name in ("OpenXRBuiltInEyes", "OpenXRD3D11Scheduler", "CameraLifetime"):
                self.assertNotEqual(original, adapted)
                with self.assertRaises(ValueError):
                    build.project(name, adapted)
            else:
                self.assertEqual(original, adapted)
        scheduler = build.project("OpenXRD3D11Scheduler", source("OpenXRD3D11Scheduler"))
        self.assertEqual(scheduler.count("using (var lease = new HostedCommands())"), 2)
        self.assertEqual(scheduler.count("var commands = lease.Buffer;"), 2)

    def test_receipts(self):
        player = "CHART start 2019.4.31f1 Linear Direct3D11\nCHART unchanged=480"
        events = ["bound=Linear D3D11 Built-in format=28 openvr=absent"]
        events += [f"pair={n} generation=1 frame={n+1} time={11111111*n} restored=yes" for n in range(1, 9)]
        events += ["cleanup phase=Drained tick=10 failedCall=none loaderError=0 failure=-2147483648 "
                   "restart=None reason=0 outcome=Skipped finished=10 color=0 space=0 session=0 instance=0",
                   "submitted=8 valid=8 time=88888888 error=0", "restored=yes drained=yes openvr=absent passes=18"]
        log = "[Info] UGEVR_HOST inactive=opt_in_required\n" + "\n".join("[Info] HOST_STEREO " + e for e in events)
        self.assertEqual(verify(player, log), 18)
        for old, new in (("pair=4", "pair=3"), ("format=28", "format=29"), ("valid=8", "valid=7"),
                         ("instance=0", "instance=-1"), ("openvr=absent", "openvr=loaded"),
                         ("drained=yes", "drained=no"), ("passes=18", "passes=321"),
                         ("inactive=opt_in_required", "startup=LateUpdate"), ("time=11111111", "time=0")):
            with self.subTest(old=old), self.assertRaises(ValueError):
                verify(player, log.replace(old, new))
        for invalid in (log + "\nHOST_STEREO failed=late", log + log, log.split("cleanup")[0]):
            with self.assertRaises(ValueError):
                verify(player, invalid)
        for invalid in (player.replace("Linear", "Gamma"), player + "\nCHART changed 47",
                        player.replace("Direct3D11", "Direct3D12"), player + "\nMissingMethodException: bad"):
            with self.assertRaises(ValueError):
                verify(invalid, log)


if __name__ == "__main__":
    unittest.main()
