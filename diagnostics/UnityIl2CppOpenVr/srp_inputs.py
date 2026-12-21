"""Inspect or stage the explicit local SRP 7.7.1 package closure. Never run Unity."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from diagnostics.support_bundle import local_stat, read_local

CORE = ("com.unity.render-pipelines.core", "com.unity.shadergraph")
CLASSES = {
    "URP": ("BuildOpenVrUniversal.cs", ("com.unity.render-pipelines.universal",)),
    "HDRP": ("BuildOpenVrHighDefinition.cs", ("com.unity.render-pipelines.high-definition",
                                             "com.unity.render-pipelines.high-definition-config",
                                             "com.unity.visualeffectgraph")),
}
MODULES = {"com.unity.ugui", "com.unity.modules.physics", "com.unity.modules.video",
           "com.unity.modules.animation", "com.unity.modules.imageconversion"}
HDRP_JSON_MODULE = "com.unity.modules.jsonserialize"
VERSION = "7.7.1"
HERE = Path(__file__).resolve().parent


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def capture(package, name, allowed):
    root = package.parent
    meta = json.loads(read_local(root, package / "package.json", 128 << 10))
    deps = meta.get("dependencies", {})
    require(meta["name"] == name and meta["version"] == VERSION and type(deps) is dict and
            all((k in allowed and v == VERSION) or (k in MODULES and v == "1.0.0") for k, v in deps.items()),
            "Unexpected package identity or dependency")
    files = {}
    todo = [package]
    total = 0
    while todo:
        for item in todo.pop().iterdir():
            info = local_stat(root, item)
            if item.is_dir():
                todo.append(item)
                continue
            require(info.st_nlink == 1 and item.is_file(), "Linked or foreign package file")
            total += info.st_size
            require(total <= 512 << 20 and len(files) < 20000, "Package exceeds offline inventory bound")
            with item.open("rb") as source:
                files[item.relative_to(package).as_posix()] = hashlib.file_digest(source, "sha256").hexdigest()
    tree = hashlib.sha256(json.dumps(files, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
    return dict(files=len(files), bytes=total, tree=tree, dependencies=deps)


def inspect(cache, pipeline):
    allowed = set(CORE + CLASSES[pipeline][1])
    selected = {}
    # The stock cache directory leaf includes @version. Capture through that
    # same root, without aliases or writing links into shared cache.
    for name in sorted(allowed):
        selected[name] = capture(cache / f'{name}@{VERSION}', name, allowed)
    return dict(pipeline=pipeline, version=VERSION, packages=selected)


def stage(project, cache, approved, direct=False):
    pipeline = approved["pipeline"]
    for drive, floor in (("C:/", 10), ("X:/", 50)):
        require(shutil.disk_usage(drive).free >= floor << 30, "Storage gate")
    checked = inspect(cache, pipeline)
    require(checked == approved, "Exact approved package bytes changed")
    require(project.drive.casefold() == "x:" and project.is_absolute(), "Expected X: project")
    marker = project / ("build-inputs.json" if direct else "inputs.json")
    require(marker.is_file() and not (project / "Library").exists() and
            not (project / "Player").exists(), "Expected unimported prepared project")
    if direct:
        direct_stage = json.loads(read_local(project, marker, 128 << 10))
        expected_define = b"-define:UGEVR_DIRECT_SRP"
        if direct_stage.get("directMonoSrp") is True:
            expected_define += b",UGEVR_STEAMXR_MONO_SRP"
        require(direct_stage["directSrp"] is True and
                read_local(project, project / "Assets/csc.rsp", 128).strip() == expected_define,
                "Expected opt-in direct SRP fixture")
    private = project / "PinnedPackages"
    private.mkdir()
    allowed = set(checked["packages"])
    for name, expected in checked["packages"].items():
        destination = private / name
        shutil.copytree(cache / f"{name}@{VERSION}", destination, copy_function=shutil.copyfile)
        require(capture(destination, name, allowed) == expected, "Private dependency copy differs")
    dependencies = {name: "file:" + (private / name).as_posix() for name in checked["packages"]}
    dependencies.update({name: "1.0.0" for name in sorted(MODULES)})
    if pipeline == "HDRP":
        # HDRP 7.7.1 calls JsonUtility during diffusion profile migration.
        # Its upstream package manifest does not declare the Unity module.
        dependencies[HDRP_JSON_MODULE] = "1.0.0"
    manifest = (json.dumps(dict(dependencies=dependencies), indent=2) + "\n").encode("ascii")
    (project / "Packages/manifest.json").write_bytes(manifest)
    editor = (CLASSES[pipeline][0], "SrpPackages.cs")
    player = ("Authored" + pipeline.title() + "Eye.cs",)
    observed = {"Packages/manifest.json": hashlib.sha256(manifest).hexdigest()}
    for names, directory in ((editor, project / "Assets/Editor"), (player, project / "Assets")):
        for name in names:
            path = directory / name
            raw = (HERE / name).read_bytes()
            with path.open("xb") as dest:
                dest.write(raw)
            observed[path.relative_to(project).as_posix()] = hashlib.sha256(raw).hexdigest()
    with (project / "srp-stage.json").open("x", encoding="ascii") as dest:
        json.dump(dict(checked, stage=observed), dest, indent=2)
        dest.write("\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("cache", type=Path)
    parser.add_argument("pipeline", choices=CLASSES)
    parser.add_argument("--project", type=Path)
    parser.add_argument("--approved", type=Path)
    parser.add_argument("--direct", action="store_true")
    args = parser.parse_args()
    if args.project:
        require(args.approved, "Stage needs an independently reviewed exact input report")
        approved = json.loads(read_local(args.approved.parent, args.approved, 128 << 10))
        require(approved["pipeline"] == args.pipeline, "Mismatched approved pipeline")
        stage(args.project, args.cache, approved, args.direct)
    else:
        require(not args.approved and not args.direct, "Inspection cannot stage packages")
        print(json.dumps(inspect(args.cache, args.pipeline), indent=2))
