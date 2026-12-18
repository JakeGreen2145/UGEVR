"""Build and check the diagnostic driver's fixed, versioned profile table."""
import hashlib
import json
import math
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent / "test-hmd-driver"
IDS = ["quest3", "quest2", "quest3s", "index", "frame"]


def require(value, reason):
    if not value:
        raise ValueError(reason)


def load():
    manifest = json.loads((ROOT / "profiles.json").read_text())
    rows = manifest["profiles"]
    require(manifest["version"] == 1 and manifest["input"] == "unityvrtest" and
            [p["id"] for p in rows] == IDS, "Unsupported profile manifest")
    for p in rows:
        for key, low, high in (("width", 1024, 3000), ("height", 1024, 3000), ("hz", 72, 144),
                               ("ipdMm", 55, 75), ("cant", 0, 10)):
            require(type(p[key]) is int and low <= p[key] <= high, key)
        require(p["source"].startswith("https://"), "Missing source")
    digest = hashlib.sha256(json.dumps(manifest, sort_keys=True).encode())
    for name in ("legacy.json", "unityvrtest_profile.json"):
        digest.update((ROOT / "driver/resources/input" / name).read_bytes())
    return rows, digest.hexdigest()


def model(p, fingerprint):
    return f"DIAGNOSTIC SIMULATED HMD {p['id']} {fingerprint}"


def generate():
    rows, fingerprint = load()
    print("constexpr DisplayProfile profiles[] = {")
    for p in rows:
        values = ", ".join(str(p[key]) for key in ("width", "height", "hz", "ipdMm", "cant"))
        print('    {' + values + ', "' + model(p, fingerprint) + '"},')
    print("};")


def verify(p, fingerprint, data):
    require(data["serial"] == "unityvr-diagnostic-simulated-hmd-001" and
            data["model"] == model(p, fingerprint) and data["valid"] is True and data["connected"] is True, "Identity")
    require(abs(data["refreshHz"] - p["hz"]) < 0.001, "Refresh")
    width, height = p["width"], p["height"]
    require(data["viewports"] == [[0, 0, width, height], [width, 0, width, height]], "Viewport")
    # SteamVR applies its own render scale and rounds the render target.
    w, h = data["width"], data["height"]
    require(w > 0 and h > 0 and abs(w - h*p["width"]/p["height"]) <= 8, "Render aspect")
    require(data["hands"] == ["unityvrtest", "unityvrtest"], "Controller roles")
    require(len(data["eyeToHead"]) == len(data["projectionRaw"]) == 2, "Stereo")
    angle = math.radians(p["cant"])
    c, s = math.cos(angle), math.sin(angle)
    for i, sign in enumerate((1, -1)):
        expected = [c, 0, sign*s, -sign*p["ipdMm"]/2000, 0, 1, 0, 0, -sign*s, 0, c, 0]
        matrix = data["eyeToHead"][i]
        require(len(matrix) == 12 and all(abs(a-b) < 1e-5 for a, b in zip(matrix, expected)), "Eye transform")
        raw = data["projectionRaw"][i]
        require([raw[key] for key in ("left", "right", "top", "bottom")] == [-1, 1, -1, 1], "Projection")
    return dict(simulated=True, profile=p["id"], fingerprint=fingerprint, target=[w, h],
                refreshHz=data["refreshHz"], hands=data["hands"])


if __name__ == "__main__":
    if sys.argv[1:] == ["generate"]:
        generate()
    else:
        rows, fingerprint = load()
        print(json.dumps(verify(rows[IDS.index(sys.argv[1])], fingerprint,
                                json.loads(Path(sys.argv[2]).read_text(encoding="utf-8-sig")))))
