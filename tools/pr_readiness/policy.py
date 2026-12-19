"""Shadow policy. All arguments except receipt bodies come from the trusted caller."""
from dataclasses import dataclass
from pathlib import Path
import re
import shutil
import subprocess

NAME = "UGEVR readiness"
REPO = "JakeGreen2145/UGEVR"
SINGLE_APP_ID = 6294629
SHA = re.compile("[0-9a-f]{40}")
UNSAFE = re.compile(r'[\x00-\x1f\x7f-\x9f<>:"\\|?*]')
DEVICE = re.compile(r"CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³]", re.I)
RUNTIME = {"src", "sdk", "controller", "frontend", "adapters", "scripts",
           "vendor", "diagnostics"}
EXTENSIONS = set("cs csproj props py ps1 cmd lua json cfg txt shader c cpp h hpp inl "
                 "xml html vrsettings openvr vrchap vrdrivermanifest md dll lib".split())


def git(*args):
    executable = shutil.which("git")
    if not executable or Path(executable).resolve().is_relative_to(Path.cwd()):
        raise ValueError("trusted Git installation required")
    return subprocess.check_output([executable, "--no-replace-objects", *args]).decode("utf-8")


def changes(base, head):
    if not all(SHA.fullmatch(value) for value in (base, head)):
        raise ValueError
    # Include both sides of renames. Never parse quoted or line-delimited filenames.
    ancestor, = git("merge-base", "--all", base, head).splitlines()
    modes = git("diff", "--raw", "--no-renames", "-z", ancestor, head).split("\0")
    for entry in modes[:-1:2]:
        if not set(entry[1:].split()[:2]) <= {"000000", "100644", "100755"}:
            raise ValueError
    return git("diff", "--name-only", "--no-renames", "-z", ancestor, head).split("\0")[:-1]


def category(path):
    # Reject ambiguous Git names before applying any prefix or suffix rule.
    if UNSAFE.search(path) or any(
            not part or part.endswith((" ", ".")) or part.lower() == ".git"
            or DEVICE.fullmatch(part.partition(".")[0].rstrip(" "))
            for part in path.split("/")):
        return "unknown"
    root, _, rest = path.partition("/")
    if path in {"README.md", "GLOSSARY.md", "AGENTS.md", "THIRD_PARTY_NOTICES.md",
                "vendor/BepInEx-LICENSE", "vendor/Valve-OpenVR-LICENSE", "vendor/openxr/LICENSE"}:
        return "docs"
    if path in {".gitignore", ".gitattributes"}:
        return "policy"
    if path in {"NuGet.Config", "scripts/templates/.gitattributes"}:
        return "runtime"
    if not rest:
        return "unknown"
    if root == "docs":
        if rest.startswith("examples/"):
            return "runtime" if rest.endswith((".cfg", ".txt")) else "unknown"
        if rest.endswith(".md") or rest in {"validation.json", "wayfinder/feature-target.json"}:
            return "docs"
    if path.startswith(("tools/pr_readiness/", "tools/validation_queue/")) and path.endswith(
            (".md", ".py", ".json")):
        return "policy"
    if path.startswith(".github/workflows/") and path.endswith(
            (".yml", ".yaml", ".yml.example", ".yaml.example")):
        return "policy"
    if root == "tests" and rest.endswith((".cs", ".csproj", ".py", ".md", ".json", ".ps1",
                                          ".c", ".cpp", ".h", ".cmd", ".txt")):
        return "tests"
    if root in RUNTIME and rest.rpartition(".")[2] in EXTENSIONS:
        return "runtime"
    return "unknown"


def plan(paths):
    groups = {category(path) for path in paths}
    checks = {"links", "evidence", "policy"}
    if groups & {"runtime", "tests"}:
        checks.update(("controller", "authoring", "spectator"))
    if any("smoke" in p.lower() or "save" in p.lower() for p in paths):
        checks.add("saves")
    if any(p.startswith("tools/validation_queue/") for p in paths):
        checks.add("queue")
    return groups, checks


@dataclass(frozen=True)
class Subject:
    pr: int
    head: str
    base: str
    dependencies: dict
    repo: str = REPO

    def valid(self):
        return (self.repo == REPO and type(self.pr) is int and self.pr > 0
                and SHA.fullmatch(self.head) and SHA.fullmatch(self.base)
                and isinstance(self.dependencies, dict)
                and all(re.fullmatch("[a-z0-9][a-z0-9._-]{0,95}", key) and SHA.fullmatch(value)
                        for key, value in self.dependencies.items()))


@dataclass(frozen=True)
class Proof:
    # Trusted current request metadata, separate from the untrusted receipt.
    base: str
    request_sha256: str
    attempt: int
    scope: str
    receipt: dict


def compare_base_reuse(old, current, paths):
    """Optional Git context for an authority considering desktop re-attestation only."""
    if (not paths or "unknown" in plan(paths)[0] or old == current
            or not SHA.fullmatch(old) or not SHA.fullmatch(current)):
        return None
    if git("merge-base", old, current).strip() != old:
        return None
    delta = changes(old, current)
    if not delta or not all(p not in paths and p.startswith("docs/") and p.endswith(".md")
                            and category(p) == "docs" for p in delta):
        return None
    return dict(previous_base=old, current_base=current, paths={"docs": sorted(delta)},
                authoritative=False, rebind_required=True)


def verified(subject, kind, proof, trusted, revoked):
    scopes = {"review"} if kind == "review" else {"controlled", "simulated", "gameplay"}
    if proof.scope not in scopes:
        return False
    expected = dict(repo=subject.repo, pr=subject.pr, head=subject.head, base=subject.base,
                    dependencies=subject.dependencies, kind=kind, scope=proof.scope,
                    request_sha256=proof.request_sha256, attempt=proof.attempt)
    from tools.validation_queue.publisher import verify

    return verify(proof.receipt, expected, trusted=trusted, revoked=revoked) is True


def evaluate(subject, paths, results, proofs, *, trusted, revoked):
    reasons = []
    groups, checks = plan(paths)
    if not paths or not subject.valid():
        reasons.append("INVALID_INPUT")
    if "unknown" in groups:
        reasons.append("UNKNOWN_PATH")
    failed = sorted(c for c in checks if results.get(c) is not True)
    if failed:
        reasons.append("PORTABLE_FAILED")
    statuses = {"desktop": "not_required"}
    for kind in ("review", "desktop"):
        if kind == "desktop" and "runtime" not in groups:
            continue
        proof = proofs.get(kind)
        if proof is None:
            statuses[kind] = "missing"
            reasons.append(kind.upper() + "_REQUIRED")
            continue
        try:
            if proof.base != subject.base:
                statuses[kind] = "rebind_required"
                reasons.append("REBIND_REQUIRED")
                continue
            if proof.receipt.get("app_id") == SINGLE_APP_ID:
                statuses[kind] = "independent_decisions_required"
                reasons.append("INDEPENDENT_DECISIONS_REQUIRED")
                continue
            passed = verified(subject, kind, proof, trusted, revoked)
        except Exception:
            # Includes absent publisher and malformed proof data.
            passed = False
        statuses[kind] = "passed" if passed else "invalid"
        if not passed:
            reasons.append("INVALID_EVIDENCE")
    return dict(name=NAME, shadow=True, ready=not reasons, reasons=sorted(set(reasons)),
                groups=sorted(groups), portable=sorted(checks), failed=failed, **statuses)
