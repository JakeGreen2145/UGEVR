import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from diagnostics.Unity6OpenVRFixture.verify_geometry import MARKERS, verify
from diagnostics.Unity6OpenVRFixture.verify_association import IL2CPP_PAYLOAD, OBSERVER_REPLY, replay as replay_association


class GeometryReplay(unittest.TestCase):
    def test_signed_disparity_refuses_swapped_stale_and_flat(self):
        width = height = 32
        key = dict(generation=2, frame=17, revision=1, present=80)
        left = dict(near=[19.5, 8.5], far=[13.5, 19.5])
        right = dict(near=[12.5, 8.5], far=[10.5, 19.5])

        formats = dict(left=28, right=87)

        def image(points, eye, tag_key, hud):
            result = bytearray(width * height * 4)
            for name, (x, y) in points.items():
                for row in range(int(y), int(y) + 2):
                    for column in range(int(x), int(x) + 2):
                        start = (row * width + column) * 4
                        result[start:start + 4] = MARKERS[name]
            for band in range(3):
                column = (2 * band + 1) * width // 6
                start = (height // 2 * width + column) * 4
                gen, frame = tag_key["generation"], tag_key["frame"]
                pixel = (255, gen, frame + band, 255) if eye == "left" else (gen, 255, frame + 2 - band, 255)
                result[start:start + 4] = bytes(pixel)
            if eye in hud:
                offset = ((height - 1 - height * 9 // 64) * width + width // 2) * 4
                result[offset:offset + 4] = bytes((0, 255, 0, 255))
            return result

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def write(name, data):
                (root / name).write_bytes(data)
                return hashlib.sha256(data).hexdigest()

            def replay(actual, reference, capture_key=key, tag_key=key, capture_formats=formats,
                       after_read=None, after_copies=None, submitted=None, mapping=None, reference_key=key,
                       reference_formats=formats, observer_changes=None, hud=()):
                eye_hashes = {eye: write(eye + ".rgba", image(points, eye, tag_key, hud)) for eye, points in actual.items()}
                present = capture_key["present"]
                capture = dict(key=capture_key, pid=123, processCreated=456, width=width, height=height, eyes=eye_hashes,
                               formats=capture_formats, storage="RGBA8",
                               afterCopies=present if after_copies is None else after_copies,
                               afterRead=present if after_read is None else after_read)
                projected = dict(key=reference_key, width=width, height=height, projected=reference, formats=reference_formats)
                submit_key = {name: value for name, value in reference_key.items() if name != "present"}
                submit = dict(key=submit_key, pid=123, processCreated=456, status="Submitted", left=0, right=0)
                submit_hash = write("submit.json", json.dumps(dict(submit, **(submitted or {}))).encode())
                present = reference_key["present"]
                observer = dict(pid=124, processCreated=457, priorPresent=max(1, present - 1),
                                afterCopies=present, afterRead=present, openingQpc=100, closingQpc=200,
                                qpcFrequency=1000, tags=dict(
                                    left=[[255, 2, 17 + i, 255] for i in range(3)],
                                    right=[[2, 255, 19 - i, 255] for i in range(3)]))
                observed = dict(key=reference_key, pid=123, processCreated=456, submitSha256=submit_hash,
                                observer=dict(observer, **(observer_changes or {})))
                return verify(root, write("capture.json", json.dumps(capture).encode()),
                              write("reference.json", json.dumps(projected).encode()), submit_hash,
                              write("present.json", json.dumps(dict(observed, **(mapping or {}))).encode()))

            original = dict(left=left, right=right)
            evidence = replay(original, original)
            self.assertEqual(evidence["signedDisparityPx"], dict(near=7, far=3))
            self.assertFalse(evidence["openVRQualified"])
            srgb = dict(left=29, right=29)
            self.assertEqual(replay(original, original, capture_formats=srgb, reference_formats=srgb), evidence)
            for unsupported in (27, 91):
                wrong_formats = dict(left=unsupported, right=unsupported)
                with self.subTest(format=unsupported), self.assertRaisesRegex(ValueError, "active mirror format"):
                    replay(original, original, capture_formats=wrong_formats, reference_formats=wrong_formats)
            with self.assertRaisesRegex(ValueError, "disagrees with projection"):
                replay(dict(left=right, right=left), original)
            with self.assertRaisesRegex(ValueError, "frame differ"):
                replay(original, original, dict(key, present=81))
            with self.assertRaisesRegex(ValueError, "in-image frame"):
                replay(original, original, tag_key=dict(key, frame=18))
            with self.assertRaisesRegex(ValueError, "in-image frame"):
                replay(original, original, tag_key=dict(key, generation=3))
            with self.assertRaisesRegex(ValueError, "active mirror format"):
                replay(original, original, capture_formats=dict(left=87, right=87))
            with self.assertRaisesRegex(ValueError, "presentation changed"):
                replay(original, original, after_read=81)
            with self.assertRaisesRegex(ValueError, "presentation changed"):
                replay(original, original, after_copies=81)
            for submitted in (dict(pid=321), dict(processCreated=457), dict(key=dict(key, frame=18)), dict(key=dict(key, revision=2)),
                              dict(key=dict(key, present=81)), dict(right=102)):
                with self.subTest(submitted=submitted), self.assertRaisesRegex(ValueError, "authenticated submission"):
                    replay(original, original, submitted=submitted)
            for mapping in (dict(key=dict(key, present=81)), dict(processCreated=457),
                            dict(submitSha256="0" * 64)):
                with self.subTest(mapping=mapping), self.assertRaisesRegex(ValueError, "Submit-to-present"):
                    replay(original, original, mapping=mapping)
            largest = dict(key, present=2**32 - 1)
            self.assertEqual(replay(original, original, largest, reference_key=largest)["key"], largest)
            for present in (0, 2**32):
                out_of_range = dict(key, present=present)
                with self.subTest(present=present), self.assertRaisesRegex(ValueError, "frame differ"):
                    replay(original, original, out_of_range, reference_key=out_of_range)
            with self.assertRaisesRegex(ValueError, "independent observer receipt"):
                replay(original, original, mapping={"observer": {}})
            for observer_changes in (dict(pid=123), dict(priorPresent=80), dict(afterCopies=81)):
                with self.subTest(observer=observer_changes), self.assertRaisesRegex(ValueError, "observer custody or timing"):
                    replay(original, original, observer_changes=observer_changes)
            crossed = dict(left=[[2, 255, 19 - i, 255] for i in range(3)],
                           right=[[255, 2, 17 + i, 255] for i in range(3)])
            with self.assertRaisesRegex(ValueError, "wrong independent observer tag"):
                replay(original, original, observer_changes=dict(tags=crossed))
            flat = dict(left=left, right=left)
            with self.assertRaisesRegex(ValueError, "signed depth-dependent"):
                replay(flat, flat)

            def association(*, hud=("left", "right"), fault=None, live=False, il2cpp=False, urp=False, hdrp=False):
                replay(original, original, hud=hud)
                mirrors = root / "mirrors"
                mirrors.mkdir(exist_ok=True)
                for eye in original:
                    (root / (eye + ".rgba")).replace(mirrors / (eye + ".rgba"))
                pins = {name: hashlib.sha256((root / name).read_bytes()).hexdigest()
                        for name in ("present.json", "reference.json", "capture.json", "submit.json")}

                def record(name, data):
                    pins[name] = write(name, json.dumps(data).encode())

                scored = dict(nonce="a" * 64, brokerNonceSha256="b" * 64, adapterLuid="0" * 15 + "1",
                              submitSha256=pins["submit.json"], scene=dict(pid=123, processCreated=456),
                              observer=dict(pid=124, processCreated=457), broker=dict(pid=125, processCreated=455),
                              compositor=dict(pid=126, processCreated=455))
                record("association-handoff.json", scored)
                observed = dict(scored)
                if fault == "wrong PID":
                    observed["observer"] = dict(pid=129, processCreated=457)
                if fault == "wrong nonce":
                    observed["brokerNonceSha256"] = "d" * 64
                if fault == "wrong digest":
                    observed["submitSha256"] = "d" * 64
                record("binding.json", dict(handoff=observed, presentSha256=pins["present.json"]))
                record("queue-copy.json", dict(**scored["scene"], generation=2, frame=17, revision=1,
                       adapterLuid=scored["adapterLuid"], leftTextureToken=1, rightTextureToken=2,
                       leftFence=1, rightFence=0 if fault == "bad fence" else 2, submitSha256=pins["submit.json"]))
                for step in range(1, 5):
                    record(f"sentinel-{step}.json", dict(**scored["scene"], status="Submitted", left=0, right=0,
                           key=dict(generation=2, frame=17 + step, revision=1)))
                later = dict(scored, nonce=scored["nonce"] if fault == "replay" else "c" * 64,
                             submitSha256=pins["sentinel-4.json"])
                record("sentinel-association-handoff.json", later)
                index = 80 if fault == "no advance" else 92
                sentinel_tags = dict(left=[[255, 2, 21 + i, 255] for i in range(3)],
                                     right=[[2, 255, 23 - i, 255] for i in range(3)])
                if fault == "crossed":
                    sentinel_tags["left"], sentinel_tags["right"] = sentinel_tags["right"], sentinel_tags["left"]
                sentinel_observer = dict(**scored["observer"], priorPresent=81, afterCopies=index, afterRead=index,
                                         openingQpc=300, closingQpc=400, qpcFrequency=1000, tags=sentinel_tags)
                record("sentinel-present.json", dict(**scored["scene"], submitSha256=pins["sentinel-4.json"],
                       key=dict(key, frame=21, present=index), observer=sentinel_observer))
                record("sentinel-binding.json", dict(handoff=later, presentSha256=pins["sentinel-present.json"]))
                record("association-terminal.json", dict(broker=scored["broker"], compositor=scored["compositor"],
                       sceneShutdown=True, observerShutdown=True, compositorExit=128 if fault == "unclean" else 0,
                       sentinelPresentSha256=pins["sentinel-present.json"]))
                if fault == "missing submit":
                    del pins["sentinel-2.json"]
                if fault == "missing fence":
                    del pins["queue-copy.json"]
                if live and fault != "offline only":
                    capture_pins = json.loads((root / "capture.json").read_bytes())["eyes"]
                    eye_hashes = b"".join(bytes.fromhex(capture_pins[eye]) for eye in ("left", "right"))
                    for prefix in ("", "sentinel-"):
                        typed = json.loads((root / (prefix + "present.json")).read_bytes())
                        witness = typed["observer"]
                        source = typed["key"]
                        tags = bytes(v for eye in ("left", "right") for pixel in witness["tags"][eye] for v in pixel)
                        if fault == "native tampered" and not prefix:
                            tags = tags[12:] + tags[:12]
                        name = prefix + "native-observer.bin"
                        pins[name] = write(name, OBSERVER_REPLY.pack(
                            1, witness["pid"], typed["pid"], source["present"], witness["afterCopies"],
                            witness["afterRead"], witness["priorPresent"], witness["processCreated"], typed["processCreated"],
                            source["generation"], source["frame"], source["revision"], 1, 2, 3,
                            witness["openingQpc"], witness["closingQpc"], witness["qpcFrequency"],
                            28, 87, bytes.fromhex(typed["submitSha256"]), tags, width, height,
                            bytes([1]) * 64 if fault == "native eye digest" else eye_hashes))
                    job = dict(exit_code=0, clean_pass=True, drained_cleanly=True, root_in_private_job=True,
                               timed_out=False, terminated_on_timeout=False, terminated_stragglers=False,
                               job_final=dict(active=0, terminated=0, pids=[], total=2))
                    record("player-job.json", dict(job, root_pid=123, root_created_filetime=456,
                           root_image="X:/stage/Player/D3D12OpenVRFixture.exe"))
                    record("runtime-job.json", job)
                    record("runtime-after.json", dict(samples=[dict(owned=[], runtimeOrServices=[])] * 2))
                    loaded = {name: dict(path=name, sha256="f" * 64) for name in ("openvr_api.dll", "vrclient_x64.dll")}
                    record("observer-module-observations.json", loaded)
                    if fault == "foreign loader":
                        loaded["openvr_api.dll"] = dict(path="foreign", sha256="f" * 64)
                    if il2cpp and fault != "missing AOT package":
                        manifest = dict.fromkeys(IL2CPP_PAYLOAD, "d" * 64)
                        if fault == "missing metadata":
                            del manifest[IL2CPP_PAYLOAD[1]]
                        record("package.json", dict(sourceDirty=False, player=manifest))
                        if fault != "missing assembly":
                            loaded["gameassembly.dll"] = dict(
                                path="X:/stage/Player/GameAssembly.dll" if fault != "foreign assembly" else
                                "X:/foreign/GameAssembly.dll",
                                sha256="d" * 64 if fault != "wrong assembly digest" else "e" * 64)
                    record("player-module-observations.json", loaded)
                    proof = dict(
                        brokerNonceSha256=scored["brokerNonceSha256"], observer=scored["observer"],
                        broker=scored["broker"], observerExeSha256="e" * 64,
                        playerJob=pins["player-job.json"], runtimeJob=pins["runtime-job.json"],
                        runtimeAfter=pins["runtime-after.json"], observerModules=pins["observer-module-observations.json"])
                    if urp and fault != "missing URP":
                        record("urp-pipeline.json", dict(
                            **scored["scene"], pipeline="URP", asset="OpenVRUniversalPipeline",
                            scoredCameraFrame=70, sentinelCameraFrame=80,
                            scoredSubmitSha256=pins["submit.json"], sentinelSubmitSha256=pins["sentinel-4.json"]))
                        changes = {
                            "wrong asset": dict(asset="Unrelated"),
                            "wrong URP type": dict(pipeline="HDRP"),
                            "foreign camera": dict(pid=124),
                            "stale camera": dict(sentinelCameraFrame=70),
                            "non-integer camera": dict(scoredCameraFrame=True),
                            "wrong URP submit digest": dict(sentinelSubmitSha256=pins["submit.json"]),
                        }
                        if fault in changes:
                            pipeline_receipt = json.loads((root / "urp-pipeline.json").read_bytes())
                            record("urp-pipeline.json", dict(pipeline_receipt, **changes[fault]))
                    if hdrp:
                        record("hdrp-pipeline.json", dict(
                            **scored["scene"], pipeline="URP" if fault == "wrong HDRP type" else "HDRP",
                            asset="OpenVRUniversalPipeline" if fault == "wrong HDRP asset" else "OpenVRHighDefinitionPipeline",
                            scoredCameraFrame=70, sentinelCameraFrame=70 if fault == "stale HDRP camera" else 80,
                            scoredSubmitSha256=pins["submit.json"], sentinelSubmitSha256=(
                                pins["submit.json"] if fault == "wrong HDRP submit digest" else pins["sentinel-4.json"])))
                        profile = "il2cpp-d3d12-hdrp" if il2cpp else "mono-d3d12-hdrp"
                        proof.update(sceneProfile="mono-d3d12-urp" if fault == "wrong HDRP profile" else profile,
                                     pipelineReceipt="d" * 64 if fault == "wrong HDRP receipt" else pins["hdrp-pipeline.json"])
                        if fault in ("missing HDRP", "dropped HDRP pin"):
                            del pins["hdrp-pipeline.json"]
                    record("association-live.json", proof)
                return replay_association(root, pins, live=live, require_il2cpp=il2cpp, require_urp=urp,
                                          require_hdrp=hdrp and fault != "dropped HDRP pin")

            evidence = association()
            self.assertTrue(evidence["associationReplayPassed"] and evidence["sentinelReplayPassed"]
                            and evidence["queueCopyReplayPassed"])
            self.assertEqual((evidence["scoredPresent"], evidence["sentinelPresent"]), (80, 92))
            for flag in ("independentAssociation", "matrixQualified", "consumerRetired", "appQueueCopyRetired",
                         "compositorRingOverwrittenAndMirrored"):
                self.assertFalse(evidence[flag])
            with self.assertRaisesRegex(ValueError, "same-present recenter HUD"):
                association(hud=("left",))
            for fault, message in (("wrong PID", "handoff does not match"), ("wrong nonce", "handoff does not match"),
                                   ("wrong digest", "handoff does not match"), ("replay", "replayed"),
                                   ("crossed", "observer tag"), ("no advance", "did not advance"),
                                   ("missing submit", "missing external"), ("unclean", "clean runtime"),
                                   ("missing fence", "missing external"), ("bad fence", "queue copy evidence")):
                with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, message):
                    association(fault=fault)
            self.assertTrue(association(live=True)["matrixQualified"])
            aot = association(live=True, il2cpp=True)
            self.assertTrue(aot["matrixQualified"])
            self.assertFalse(aot["consumerRetired"])
            self.assertEqual(aot["scriptingBackend"], "IL2CPP")
            for il2cpp in (False, True):
                urp = association(live=True, il2cpp=il2cpp, urp=True)
                self.assertEqual(urp["pipeline"], "URP")
                self.assertTrue(urp["matrixQualified"])
                self.assertFalse(urp["consumerRetired"])
            for fault in ("wrong asset", "wrong URP type", "foreign camera", "stale camera", "non-integer camera",
                          "wrong URP submit digest"):
                with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, "exact Scene and both submissions"):
                    association(live=True, urp=True, fault=fault)
            with self.assertRaisesRegex(ValueError, "original live camera evidence"):
                association(live=True, urp=True, fault="missing URP")
            for il2cpp in (False, True):
                with self.subTest(hdrp=True, il2cpp=il2cpp):
                    hdrp = association(live=True, il2cpp=il2cpp, hdrp=True)
                    self.assertEqual(hdrp["pipeline"], "HDRP")
                    self.assertTrue(hdrp["matrixQualified"])
                    self.assertFalse(hdrp["consumerRetired"])
                    self.assertEqual(hdrp.get("scriptingBackend"), "IL2CPP" if il2cpp else None)
            for fault in ("wrong HDRP type", "wrong HDRP asset", "stale HDRP camera", "wrong HDRP submit digest"):
                with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, "HDRP camera evidence"):
                    association(live=True, hdrp=True, fault=fault)
            for fault, message in (("missing HDRP", "original live camera evidence"),
                                   ("dropped HDRP pin", "live custody"),
                                   ("wrong HDRP profile", "HDRP custody"),
                                   ("wrong HDRP receipt", "HDRP custody")):
                with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, message):
                    association(live=True, hdrp=True, fault=fault)
            with self.assertRaisesRegex(ValueError, "Ambiguous live render pipeline evidence"):
                association(live=True, urp=True, hdrp=True)
            for fault in ("missing metadata", "missing assembly", "foreign assembly", "wrong assembly digest"):
                with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, "original AOT package"):
                    association(live=True, il2cpp=True, fault=fault)
            with self.assertRaisesRegex(ValueError, "pinned live AOT package"):
                association(live=True, il2cpp=True, fault="missing AOT package")
            for fault, message in (("offline only", "missing external"), ("native tampered", "observer tag"),
                                   ("native eye digest", "original observer eye layout"),
                                   ("foreign loader", "different runtime images")):
                with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, message):
                    association(fault=fault, live=True)


if __name__ == "__main__":
    unittest.main()
