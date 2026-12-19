"""Verify the exact injector eye captures from one controlled player attempt."""
import argparse
import json
import math
import re
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw


def require(condition, message):
    if not condition:
        raise ValueError(message)


def vector(s):
    values = tuple(map(float, s.split(",")))
    require(all(map(math.isfinite, values)), "nonfinite sample")
    return values


def add(a, b):
    return tuple(x + y for x, y in zip(a, b))


def sub(a, b):
    return tuple(x - y for x, y in zip(a, b))


def cross(a, b):
    x, y, z = a
    i, j, k = b
    return y*k-z*j, z*i-x*k, x*j-y*i


def rotate(q, v, inverse=False):
    axis, w = q[:3], q[3]
    if inverse:
        axis = tuple(-x for x in axis)
    c = cross(axis, v)
    return add(v, tuple(2*(w*x+y) for x, y in zip(c, cross(axis, c))))


def project(sample, optical, size, x, y):
    opening, orientation, head, rotation = sample
    bounds, matrix = optical
    point = add(opening, rotate(orientation, (x, y, 1)))
    hx, hy, hz = rotate(rotation, sub(point, head), inverse=True)
    a,b,c,tx,d,e,f,ty,g,h,i,tz = matrix
    # OpenVR reports right-handed eye-to-head. Apply inverse in that basis.
    delta = (hx-tx, hy-ty, -hz-tz)
    ex, ey, ez = (sum(u*v for u,v in zip(row, delta))
                  for row in ((a,d,g), (b,e,h), (-c,-f,-i)))
    require(ez > 0, "panel corner behind eye")
    l, r, top, bottom = bounds
    return (size[0]*(ex/ez-l)/(r-l), size[1]*(bottom-ey/ez)/(bottom-top))


def check_pixels(image, sample, optical, scenario, phase):
    corners = [project(sample, optical, image.size, x, y)
               for x in (-.3, .3) for y in (-.1, .1)]
    xs, ys = zip(*corners)
    target = (min(xs), min(ys), max(xs), max(ys))
    require(2 < target[0] < target[2] < image.width-2 and
            2 < target[1] < target[3] < image.height-2, "projected panel clipped")
    actual = image.getbbox()
    require(actual and all(abs(a-b) <= 4 for a,b in zip(actual,target)),
            f"panel bounds {actual} expected {target}")

    def color(x, y, expected):
        u, v = project(sample, optical, image.size, (x-300)/1000, (100-y)/1000)
        pixel = image.getpixel((int(u), int(v)))
        require(max(abs(a-b) for a,b in zip(pixel, expected)) <= 8,
                f"{phase} UV {(x,y)} at {(u,v)} got {pixel} expected {expected}")

    selected = (14,77,87) if phase == "hover" else (255,203,93)
    color(55,55,selected if scenario != "close" else (24,43,63))
    color(455,55,selected if scenario == "close" else (24,43,63))
    color(410,55,(9,17,30))
    # Glyph ink near the top of the first R in RECENTER, and background above it.
    pressed_left = phase == "pressed" and scenario != "close"
    color(74,118 if pressed_left else 114,(9,17,30) if pressed_left else (248,252,255))
    color(74,92,selected if scenario != "close" else (24,43,63))
    return target


def verify(root, scenario):
    probe = json.loads((root/"simulator-probe.json").read_text(encoding="utf-8-sig"))
    isolation = json.loads((root/"simulator-isolation.json").read_text(encoding="utf-8-sig"))
    final_audit = json.loads((root/"simulator-final-driver-audit.json").read_text(encoding="utf-8-sig"))
    require(probe["serial"]=="unityvr-diagnostic-simulated-hmd-001" and
            probe["valid"] is True and probe["connected"] is True and probe["focusProcess"]==0 and
            probe["trackingResult"]=="Running_OK" and isolation["serverPid"]>0,
            "missing isolated simulator admission")
    initial_audit = isolation["driverAudit"]
    for audit in (initial_audit, final_audit):
        require(audit["serverVersion"] == "2.19.7" and audit["loadedDrivers"] == ["unityvrtest"] and
                audit["serial"] == probe["serial"] and
                audit["serverPid"] == isolation["serverPid"] and audit["config"] == initial_audit["config"] and
                audit["driverPath"] == initial_audit["driverPath"] and audit["gracefulExit"] is False,
                "server driver inventory does not match isolated simulator")
    outcome = json.loads((root/"exit.json").read_text(encoding="utf-8-sig"))
    require(outcome["scenario"] == scenario, "scenario receipt mismatch")
    require(outcome["exit"] == 0 and not outcome["timedOut"], f"player exit {outcome}")
    log = (root/"player.log").read_text(encoding="utf-8-sig", errors="replace")
    require(f"PANEL_START {scenario} 2019.4.31f1 Direct3D11" in log, "unexpected runtime")
    require(not re.search(r"PANEL_FAIL|CAPTURE_WRITE_FAILED|CAPTURE_WRITE_PENDING|Final drain pending",log),
            "fixture, capture or final drain reported failure")
    require(log.count("PANEL_EXIT") == 1, "missing clean quit request")
    require(re.findall(r"PANEL_COUNTER_CONTROL edges=(\d+)", log) == ["1"], "counter positive control")
    game = re.findall(r"PANEL_GAME frames=(\d+) mouse=(\d+) submit=(\d+)", log)
    require(len(game)==1 and int(game[0][0])>0 and game[0][1:]==("0","0"), f"game input {game}")
    require("textures=0 materials=0" in log, "missing panel resource cleanup")
    off = scenario == "off"
    require(log.count("PANEL_OPEN " + ("False" if off else "True"))==1, "admission outcome")
    require(off or log.count("PANEL_DUPLICATE False")==1, "duplicate registration was not refused")
    samples = {}
    for label,g,f,*pose in re.findall(r"PANEL_SAMPLE (\w+) (\d+) (\d+) (\S+) (\S+) (\S+) (\S+)", log):
        require(label not in samples, f"duplicate {label} sample")
        samples[label]=(int(g), int(f), tuple(map(vector,pose)))
    optics = {}
    for g,f,eye,bounds,matrix in re.findall(r"PANEL_OPTICS (\d+) (\d+) ([01]) (\S+) (\S+)", log):
        key=(int(g),int(f),int(eye))
        require(key not in optics, f"duplicate optics {key}")
        optics[key]=(vector(bounds),vector(matrix))
    require(set(samples)==(set() if off else {"hover","pressed","terminal"}), "sample phases")
    evidence=root/"UnityVR-evidence"
    captures=sorted((json.loads(p.read_text()) for p in evidence.glob("capture-*.json")), key=lambda r:r["frame"])
    phases=("baseline","refused") if off else ("baseline","hover","pressed","terminal")
    require(len(captures)==len(phases), "unexpected capture count")
    require(len(list(evidence.glob("eye-*.png")))==2*len(phases) and
            len({r["frame"] for r in captures})==len(phases), "unexpected eye or receipt count")
    for phase,receipt in zip(phases,captures):
        require(receipt["evidenceVersion"]==2 and receipt["gameCameraRestored"], "receipt version or game camera restoration")
        pair=[]
        for eye in range(2):
            with Image.open(evidence/f"eye-{eye}-{receipt['frame']}.png") as png:
                image=png.convert("RGB")
            require(image.size==(receipt["eyeWidth"],receipt["eyeHeight"]), "eye dimensions")
            if phase in samples:
                g,f,pose=samples[phase]
                require((g,f)==(receipt["generation"],receipt["vrFrameId"]), f"{phase} associated with wrong pair")
            if phase in ("hover","pressed"):
                pair.append(check_pixels(image,pose,optics[g,f,eye],scenario,phase))
            else:
                require(ImageChops.difference(image,Image.new("RGB",image.size)).getbbox() is None,
                        f"{phase} eye {eye} contains non-black pixels")
        if pair:
            require(max(abs(a-b) for a,b in zip(*pair))>.5, "no stereo disparity")
            print(phase, "frame", receipt["vrFrameId"], "eye bounds", pair)
    injector_log = (root/"BepInEx"/"LogOutput.log").read_text(encoding="utf-8-sig", errors="replace")
    require(not re.search(r"CAPTURE_WRITE_FAILED|CAPTURE_WRITE_PENDING|Final drain pending",injector_log), "injector cleanup failure")
    applied=re.findall(r"CONTROLLED_PANEL applied=position_and_yaw frame=(\d+)",injector_log)
    actions=re.findall(r"CONTROLLED_PANEL action=(Recenter|Close) frame=(\d+)",injector_log)
    if scenario == "recenter":
        _,f,pose=samples["terminal"]
        motion = json.loads((root/"simulator-motion.json").read_text(encoding="utf-8-sig"))
        require(motion["requestedDeltaMeters"] == .08 and
                (root/"simulator-motion-restored.txt").read_text() == "original bytes restored",
                "missing motion command or restoration")
        for phase in ("pressed", "terminal"):
            dx, dy, dz = sub(samples[phase][2][2], samples["hover"][2][2])
            require(abs(dx-.08) <= .02 and abs(dy) <= .01 and abs(dz) <= .01,
                    f"{phase} head did not match commanded lateral translation")
            print(phase, "observed translation in metres", (dx, dy, dz))
        require(applied==[str(f)] and actions==[("Recenter",str(f))], "recenter did not apply exactly once")
        require(math.dist(captures[-1]["originPosition"],pose[2])<1e-4, "origin not set to release head")
        x,_,z=rotate(pose[3],(0,0,1))
        yaw=math.atan2(x,z)
        q=captures[-1]["originYaw"]
        require(abs(abs(q[1]*math.sin(yaw/2)+q[3]*math.cos(yaw/2))-1)<1e-5, "origin yaw differs from release head")
    else:
        expected=[("Close",str(samples["terminal"][1]))] if scenario=="close" else []
        require(not applied and actions==expected, f"unexpected completed action {applied} {actions}")
        for key in ("originPosition","originYaw"):
            require(captures[0][key]==captures[-1][key], f"{key} changed")
    print(f"PASS {scenario} exact pairs, gameplay counters, action and player cleanup")


def self_test():
    pose = ((0,0,0),(0,0,0,1),(0,0,0),(0,0,0,1))
    eye = ((-.5,.5,-.5,.5),(1,0,0,0,0,1,0,0,0,0,1,0))
    image=Image.new("RGB",(1000,1000))
    draw=ImageDraw.Draw(image)
    draw.rectangle((200,400,799,599),fill=(9,17,30))
    draw.rectangle((220,420,599,579),fill=(14,77,87))
    draw.rectangle((620,420,779,579),fill=(24,43,63))
    draw.rectangle((269,511,293,516),fill=(248,252,255))
    require(check_pixels(image,pose,eye,"recenter","hover")== (200,400,800,600),
            "identity projection")
    # At the center of a panel one metre away, this canted eye sees the
    # point 30 degrees off axis. The asymmetric frustum shifts both axes.
    canted = ((-1, .5, -.75, 1.25),
              (math.sqrt(3)/2,0,-.5,0, 0,1,0,0, .5,0,math.sqrt(3)/2,0))
    center = project(pose,canted,(1500,1000),0,0)
    require(math.dist(center,(1000-1000/math.sqrt(3),625))<1e-9,
            "asymmetric canted projection")
    for bad, phase in ((image.transpose(Image.Transpose.FLIP_TOP_BOTTOM),"hover"), (image,"pressed")):
        try:
            check_pixels(bad,pose,eye,"recenter",phase)
        except ValueError:
            continue
        raise ValueError("accepted flipped or wrong-state panel")
    print("PASS pixel reader positive, upside-down and wrong-state controls")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory",type=Path,nargs="?")
    parser.add_argument("scenario",choices=("off","recenter","close","loss","epoch"),nargs="?")
    parser.add_argument("--self-test",action="store_true")
    args=parser.parse_args()
    if args.self_test:
        self_test()
    elif args.directory and args.scenario:
        verify(args.directory,args.scenario)
    else:
        parser.error("supply a directory and scenario or --self-test")
