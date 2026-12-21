"""Check child-only SteamXR configuration without contacting the runtime."""

from pathlib import PureWindowsPath
import re

from .steamxr_evidence import document, require


MANIFEST = PureWindowsPath(r"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json")
XR_KEYS = {"XR_RUNTIME_JSON", "XR_API_LAYER_PATH", "XR_ENABLE_API_LAYERS", "XR_LOADER_DEBUG"}
VR_KEYS = {"VR_PATHREG_OVERRIDE", "VR_CONFIG_PATH", "VR_LOG_PATH", "VR_OVERRIDE"}


def staged_environment(parent, scope, registry_bytes, manifest_bytes, provider):
    """Return a child configuration candidate. This does not authorize XR startup."""
    scope = PureWindowsPath(scope)
    provider = PureWindowsPath(provider)
    require(scope.is_absolute() and scope.drive.casefold() == "x:" and
            ".." not in scope.parts and re.fullmatch(r"openvr-[0-9a-f]{32}", scope.name),
            "expected a private X simulator scope")
    require(provider.is_absolute() and provider.drive.casefold() == "x:" and
            ".." not in provider.parts and provider.name == "driver",
            "expected an exact private simulator driver directory")
    manifest = document(manifest_bytes)
    require(manifest.get("file_format_version") == "1.0.0" and
            manifest.get("runtime", {}).get("VALVE_runtime_is_steamvr") is True and
            manifest["runtime"].get("library_path") == r"bin\vrclient_x64.dll",
            "unexpected Valve runtime manifest")
    registry = document(registry_bytes)
    runtime = MANIFEST.parent
    require(registry.get("jsonid") == "vrpathreg" and type(registry.get("version")) is int and
            registry["version"] == 1 and
            registry.get("runtime") == [str(runtime)] and
            registry.get("external_drivers") == [str(provider)] and
            registry.get("config") == [str(scope / "config")] and
            registry.get("log") == [str(scope / "logs")],
            "runtime manifest and private simulator registry disagree")
    inherited = {name: value for name, value in parent.items()
                 if name.upper() not in XR_KEYS | VR_KEYS}
    inherited.update(XR_RUNTIME_JSON=str(MANIFEST), VR_OVERRIDE=str(runtime),
                     VR_PATHREG_OVERRIDE=str(scope / "openvrpaths.vrpath"),
                     VR_CONFIG_PATH=str(scope / "config"), VR_LOG_PATH=str(scope / "logs"))
    return inherited


def readiness():
    return {
        "startupAllowed": False,
        "reason": "Verified pre-call private SteamVR broker enforcement is required",
        "independentJointPresentAvailable": False,
    }
