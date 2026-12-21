"""Journaled, same-volume isolation for the two pinned Windows smoke fixtures."""
import hashlib
import json
import os
from contextlib import contextmanager
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
from uuid import uuid4


# Aggregate hashes of the reviewed world40 fixtures, including relative names
# and empty directories. Never adopt a live account as a new fixture.
FIXTURES = {
    "Firewatch": ("CampoSanto/Firewatch", "saves",
                  "cbeeb565f950e7de3e4f2e4fe3ad58c1d8271c6a057e71064c4b484c55293498"),
    "OuterWilds": ("Mobius Digital/Outer Wilds", "SteamSaves",
                   "c566e3770a05deaea540eda788ea19ed980374bd5f2a6a6868e5af586cd8249d"),
}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def inspect(path):
    info = path.lstat()
    require(not stat.S_ISLNK(info.st_mode) and
            not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT,
            "Links are forbidden in smoke saves")
    require(stat.S_ISDIR(info.st_mode) or (stat.S_ISREG(info.st_mode) and info.st_nlink == 1),
            "Unexpected file type or hard link")
    return info


def directory(path):
    for parent in reversed(path.parents):
        inspect(parent)
    info = inspect(path)
    require(stat.S_ISDIR(info.st_mode) and info.st_ino, "Expected an identifiable directory")
    return [info.st_dev, info.st_ino]


def inventory(root):
    directory(root)
    entries = {}
    def visit(folder):
        for item in folder.iterdir():
            info = inspect(item)
            key = item.relative_to(root).as_posix()
            if stat.S_ISDIR(info.st_mode):
                entries[key] = None
                visit(item)
            else:
                with item.open("rb") as stream:
                    entries[key] = hashlib.file_digest(stream, "sha256").hexdigest()
    visit(root)
    return entries


def digest(entries):
    return hashlib.sha256(json.dumps(entries, sort_keys=True).encode()).hexdigest()


def move(source, destination, identity):
    # Directory rename is same-volume and refuses existing targets on Windows.
    require(directory(source) == identity and not os.path.lexists(destination), "Unowned save path")
    source.rename(destination)


class SaveIsolation:
    def __init__(self, low, seeds, game):
        relative, self.name, self.pin = FIXTURES[game]
        self.game = game
        self.live = low / relative
        self.seed = seeds / self.name
        self.pending = self.live.parent / ".ugevr-smoke-pending"
        self.original = self.pending / "original"
        self.copy = self.pending / "disposable"
        self.journal = self.pending / "owner.json"

    def preflight(self):
        directory(self.live.parent)
        require(not os.path.lexists(self.pending), "Pending save transaction. Use Restore-SmokeSaves.ps1")
        require(digest(inventory(self.seed)) == self.pin, "Unverified disposable fixture")
        require(digest(inventory(self.live / self.name)) == self.pin, "Unrecognized account save inventory")

    def prepare(self, run):
        require(re.fullmatch("smoke-[0-9a-f]{32}", run), "Invalid smoke owner")
        self.preflight()
        before = digest(inventory(self.live))
        original_id = directory(self.live)
        # Prepare completely before publishing the recovery journal. A crash here
        # can only leave a staging directory. The original has not moved.
        stage = self.live.parent / (".ugevr-stage-" + uuid4().hex)
        stage.mkdir()
        copy = stage / "disposable"
        copy.mkdir()
        shutil.copytree(self.seed, copy / self.name)
        require(digest(inventory(copy / self.name)) == self.pin, "Fixture copy mismatch")
        state = dict(run=run, game=self.game, original=original_id, before=before, copy=directory(copy))
        with (stage / "owner.json").open("x", encoding="utf8") as stream:
            json.dump(state, stream)
            stream.flush()
            os.fsync(stream.fileno())
        move(stage, self.pending, directory(stage))
        move(self.live, self.original, original_id)
        move(self.copy, self.live, state["copy"])
        return self.verify(run)

    def owner(self, run):
        require(re.fullmatch("smoke-[0-9a-f]{32}", run), "Invalid smoke owner")
        directory(self.pending)
        inspect(self.journal)
        state = json.loads(self.journal.read_text(encoding="utf8"))
        require(state["run"] == run and state["game"] == self.game and state["copy"] != state["original"],
                "Recovery owner mismatch")
        return state

    def verify(self, run):
        state = self.owner(run)
        require(directory(self.live) == state["copy"] and digest(inventory(self.live / self.name)) == self.pin
                and directory(self.original) == state["original"]
                and digest(inventory(self.original)) == state["before"], "Save isolation verification failed")
        return dict(run=run, isolated=True, fixture=self.pin)

    def restore(self, run):
        state = self.owner(run)
        # Recover from either side of every rename. No path from journal data
        # is used for moving files. Never delete or merge game-written files.
        if os.path.lexists(self.original):
            require(directory(self.original) == state["original"], "Original directory identity changed")
            if os.path.lexists(self.live):
                move(self.live, self.copy, state["copy"])
            move(self.original, self.live, state["original"])
        require(directory(self.live) == state["original"] and digest(inventory(self.live)) == state["before"],
                "Original data inventory changed. Inspect pending journal")
        require(directory(self.copy) == state["copy"], "Disposable directory identity changed")
        # Quarantine the test tree even if a save was removed or replaced by a link.
        archive = self.live.parent / (".ugevr-retained-" + run)
        move(self.pending, archive, directory(self.pending))
        entries = inventory(archive / "disposable" / self.name)
        require(digest(entries) == self.pin, "Disposable save inventory changed. Originals restored, test tree retained")
        return dict(run=run, restored=True, fixture=self.pin,
                    saveHashes=sum(value is not None for value in entries.values()))


def local_low():
    # Ask Windows for the same account folder the player uses. Reject an
    # environment-only override or a redirected profile rather than guessing.
    import ctypes
    from uuid import UUID
    folder = UUID("A520A1A4-1780-4FF6-BD18-167343C5AF16")
    value = ctypes.c_wchar_p()
    ctypes.oledll.shell32.SHGetKnownFolderPath(folder.bytes_le, 0, None, ctypes.byref(value))
    try:
        low = Path(value.value)
    finally:
        ctypes.windll.ole32.CoTaskMemFree(value)
    require(low == Path.home() / "AppData/LocalLow", "Unexpected Windows LocalLow path")
    return low


def effective_windows_sid():
    """Read the process user SID. Refuse an impersonating thread."""
    import ctypes
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    advapi = ctypes.WinDLL("advapi32", use_last_error=True)
    kernel.GetCurrentThread.restype = wintypes.HANDLE
    kernel.GetCurrentProcess.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    kernel.LocalFree.argtypes = (wintypes.HLOCAL,)
    advapi.OpenThreadToken.argtypes = (wintypes.HANDLE, wintypes.DWORD, wintypes.BOOL,
                                       ctypes.POINTER(wintypes.HANDLE))
    advapi.OpenProcessToken.argtypes = (wintypes.HANDLE, wintypes.DWORD,
                                        ctypes.POINTER(wintypes.HANDLE))
    advapi.GetTokenInformation.argtypes = (wintypes.HANDLE, ctypes.c_int, wintypes.LPVOID,
                                           wintypes.DWORD, ctypes.POINTER(wintypes.DWORD))
    advapi.ConvertSidToStringSidW.argtypes = (wintypes.LPVOID, ctypes.POINTER(wintypes.LPWSTR))
    token = wintypes.HANDLE()
    token_query, token_user, no_token = 8, 1, 1008
    if advapi.OpenThreadToken(kernel.GetCurrentThread(), token_query, True, ctypes.byref(token)):
        kernel.CloseHandle(token)
        raise ValueError("An impersonated account cannot approve disposable save scope")
    if ctypes.get_last_error() != no_token:
        raise ctypes.WinError(ctypes.get_last_error())
    if not advapi.OpenProcessToken(kernel.GetCurrentProcess(), token_query, ctypes.byref(token)):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        size = wintypes.DWORD()
        advapi.GetTokenInformation(token, token_user, None, 0, ctypes.byref(size))
        require(size.value > 0, "Could not size the Windows user SID")
        buffer = ctypes.create_string_buffer(size.value)
        if not advapi.GetTokenInformation(token, token_user, buffer, size, ctypes.byref(size)):
            raise ctypes.WinError(ctypes.get_last_error())
        # TOKEN_USER starts with the SID_AND_ATTRIBUTES SID pointer.
        sid = ctypes.cast(buffer, ctypes.POINTER(ctypes.c_void_p)).contents
        value = wintypes.LPWSTR()
        if not advapi.ConvertSidToStringSidW(sid, ctypes.byref(value)):
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            return value.value
        finally:
            kernel.LocalFree(ctypes.cast(value, wintypes.HLOCAL))
    finally:
        kernel.CloseHandle(token)


def canonical_profile_path(value, *, file=False):
    """Admit only plain, existing local-drive paths with a unique spelling."""
    raw = os.fspath(value)
    if os.name == "nt":
        require(re.fullmatch(r"[A-Za-z]:[\\/][^\\/]+(?:[\\/][^\\/]+)*", raw),
                "Expected a plain absolute local drive path")
        components = re.split(r"[\\/]", raw[3:])
        require(all(part not in (".", "..") and not part.endswith((".", " ")) and
                    not re.search(r'[<>:"|?*\x00-\x1f]|~[0-9]+(?:\.|$)', part) and
                    not Path(part).is_reserved() for part in components),
                "Unsupported Windows path component")
    path = Path(raw)
    require(path.is_absolute() and ".." not in path.parts, "Expected an unambiguous absolute path")
    if file:
        directory(path.parent)
        require(stat.S_ISREG(inspect(path).st_mode), "Expected a regular approval file")
    else:
        directory(path)
    canonical = path.resolve(strict=True)
    require(canonical == path,
            "Filesystem path has an alias or ambiguous volume")
    return canonical


PROFILE_APPROVALS = {
    "firewatch-disposable-profile-preflight": "Firewatch",
    "outer-wilds-disposable-profile-preflight": "OuterWilds",
}


def disposable_profile_preflight(purpose, approval_file, approval_sha256):
    """Verify an independently pinned scope without reading the live save tree."""
    game = PROFILE_APPROVALS[purpose]
    require(re.fullmatch(r"[0-9a-f]{64}", approval_sha256), "Expected original approval SHA-256")
    actual_low = canonical_profile_path(local_low())
    require(actual_low.name.lower() == "locallow" and actual_low.parent.name.lower() == "appdata"
            and len(actual_low.parents) >= 4,
            "Unsupported Windows profile scope")
    profile_root = canonical_profile_path(actual_low.parents[2])
    approval_file = canonical_profile_path(approval_file, file=True)
    require(not approval_file.is_relative_to(profile_root),
            "Approval must be staged outside the profile tree")
    require(approval_file.stat().st_size <= 65536, "Expected a small approval file")
    raw = approval_file.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == approval_sha256, "Approval digest mismatch")

    def unique(pairs):
        values = dict(pairs)
        require(len(values) == len(pairs), "Ambiguous approval field")
        return values

    approval = json.loads(raw, object_pairs_hook=unique)
    require(type(approval) is dict and set(approval) == {
        "purpose", "sid", "personal_sids", "local_low", "seed"
    } and approval["purpose"] == purpose, "Wrong approval scope")
    sid = approval["sid"]
    personal = approval["personal_sids"]
    sid_pattern = r"S-1-5-21-(?:(?:0|[1-9][0-9]*)-){3}(?:0|[1-9][0-9]*)"
    require(isinstance(sid, str) and re.fullmatch(sid_pattern, sid) and
            isinstance(personal, list) and personal and
            all(isinstance(x, str) and re.fullmatch(sid_pattern, x) for x in personal) and
            len(personal) == len(set(personal)), "Expected a disposable SID and explicit personal SID exclusions")
    require(sid not in personal and effective_windows_sid() == sid, "Account is personal or outside approval")

    low = canonical_profile_path(approval["local_low"])
    require(low == actual_low, "Windows Known Folder LocalLow differs from approval")
    # Exclude the profile tree containing the approved account. The pinned
    # approval binds the exact external seed path.
    seed = canonical_profile_path(approval["seed"])
    require(not seed.is_relative_to(profile_root), "Seed must be staged outside the profile tree")
    relative, name, expected = FIXTURES[game]
    publisher = (low / relative).parent
    if os.path.lexists(publisher):
        directory(publisher)
        require(not os.path.lexists(publisher / ".ugevr-smoke-pending"),
                "Pending save transaction; preserve journal for reviewed recovery")
    require(seed.name == name and digest(inventory(seed)) == expected, "Unverified disposable fixture")
    return dict(verified=True, sid=sid, localLow=str(low), fixture=expected,
                approvalSha256=approval_sha256, scope="profile-and-staged-seed-only")


def disposable_firewatch_preflight(approval_file, approval_sha256):
    return disposable_profile_preflight("firewatch-disposable-profile-preflight", approval_file, approval_sha256)


def restore_proof(base, game):
    """Bind rollback to a pre-launch marker or the retained original controller receipts."""
    directory(base)
    prelaunch = base / "save-restore-prelaunch"
    attempted = base / "save-restore-worker-attempt"
    markers = [path for path in (prelaunch, attempted) if os.path.lexists(path)]
    require(len(markers) <= 1, "Contradictory save restore phase")
    marker = markers[0] if markers else None
    if marker is not None:
        info = inspect(marker)
        require(stat.S_ISREG(info.st_mode) and info.st_size == len(game)
                and marker.read_bytes() == game.encode("ascii"), "Invalid save restore phase marker")
    session = base / "session"
    if marker == prelaunch:
        require(not os.path.lexists(session) and not os.path.lexists(base / "worker-active"),
                "Pre-launch save restore conflicts with worker evidence")
        return None

    require(os.path.lexists(session), "Missing original controller session. Preserve the save journal")
    directory(session)

    def receipt(path):
        require(stat.S_ISREG(inspect(path).st_mode) and path.stat().st_size <= 1024 * 1024,
                "Invalid controller receipt")
        fields = {}
        for line in path.read_text(encoding="utf8").splitlines():
            if not line.strip() or line.startswith("#"):
                continue
            key, separator, raw = line.partition(":")
            require(separator and re.fullmatch(r"[A-Za-z0-9_]+", key) and key not in fields,
                    "Invalid or duplicate controller receipt field")
            value = json.loads(raw)
            require(type(value) is str, "Expected a controller string field")
            fields[key] = value
        return fields

    launch = receipt(session / "receipt.yaml")
    fields = ("run_id", "process_id", "process_start_utc_ticks", "executable", "executable_sha256")
    require(launch.get("owned_process") == "true" and launch.get("state") == "active"
            and re.fullmatch(r"[A-Za-z0-9_-]+", launch.get("run_id", ""))
            and re.fullmatch(r"[0-9a-f]{64}", launch.get("executable_sha256", ""))
            and re.fullmatch(r"[1-9][0-9]{0,9}", launch.get("process_id", ""))
            and int(launch["process_id"]) <= 2**31 - 1
            and re.fullmatch(r"[1-9][0-9]{0,18}", launch.get("process_start_utc_ticks", ""))
            and int(launch["process_start_utc_ticks"]) <= 3155378975999999999
            and Path(launch["executable"]) == base / game / (game + ".exe"),
            "Unverified original player identity")
    candidates = (session / "stop.txt", base / "timeout-stop.yaml")
    stopped = [receipt(path) for path in candidates if os.path.lexists(path)]
    require(stopped and all(
        stop.get("owned_process") == "true" and stop.get("state") == "stopped"
        and stop.get("process_alive") == "false" and stop.get("cleanup_complete") == "true"
        and stop.get("deployment_restored") == "true"
        and all(stop.get(field) == launch[field] for field in fields)
        for stop in stopped), "Missing or contradictory exact player exit receipt")
    return int(launch["process_id"])


def system_powershell():
    import ctypes
    system = ctypes.create_unicode_buffer(32768)
    length = ctypes.windll.kernel32.GetSystemDirectoryW(system, len(system))
    require(0 < length < len(system), "Windows system directory unavailable")
    return Path(system.value) / "WindowsPowerShell/v1.0/powershell.exe"


@contextmanager
def save_phase_mutex():
    """Serialize restore with automatic save preparation and worker launch."""
    import ctypes
    from ctypes import wintypes
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.argtypes = (wintypes.LPVOID, wintypes.BOOL, wintypes.LPCWSTR)
    kernel.CreateMutexW.restype = wintypes.HANDLE
    kernel.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
    kernel.WaitForSingleObject.restype = wintypes.DWORD
    kernel.ReleaseMutex.argtypes = (wintypes.HANDLE,)
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    handle = kernel.CreateMutexW(None, False, r"Local\UGEVR-Smoke-SaveOperation")
    require(handle, "Save operation mutex unavailable")
    try:
        require(kernel.WaitForSingleObject(handle, 0) in (0, 0x80), "A smoke save operation is active or unavailable")
        try:
            yield
        finally:
            kernel.ReleaseMutex(handle)
    finally:
        kernel.CloseHandle(handle)


def windows_processes():
    """Read one system process census without loading PowerShell profiles."""
    command = (
        "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; "
        "$rows=@(Get-CimInstance Win32_Process | Select-Object ProcessId,ParentProcessId,Name,CommandLine,"
        "ExecutablePath,@{Name='CreationTicks';Expression={if ($_.CreationDate) "
        "{$_.CreationDate.ToUniversalTime().Ticks}}}); "
        "ConvertTo-Json -InputObject $rows -Compress"
    )
    try:
        result = subprocess.run([system_powershell(), "-NoProfile", "-NonInteractive", "-Command", command],
                                capture_output=True, timeout=15, check=True)
    except (OSError, subprocess.SubprocessError) as error:
        raise ValueError("Save restore process scope unavailable") from error
    return json.loads(result.stdout)


def windows_argv(command):
    import ctypes
    from ctypes import wintypes
    shell = ctypes.WinDLL("shell32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    shell.CommandLineToArgvW.argtypes = (wintypes.LPCWSTR, ctypes.POINTER(ctypes.c_int))
    shell.CommandLineToArgvW.restype = ctypes.POINTER(wintypes.LPWSTR)
    kernel.LocalFree.argtypes = (wintypes.HLOCAL,)
    kernel.LocalFree.restype = wintypes.HLOCAL
    count = ctypes.c_int()
    argv = shell.CommandLineToArgvW(command, ctypes.byref(count))
    require(argv, "Cannot identify recovery wrapper command")
    try:
        return argv[:count.value]
    finally:
        kernel.LocalFree(argv)


def is_manual_restore_parent(row, own, run, game):
    """Recognize only the documented manual wrapper which started this restore."""
    if (row["ProcessId"] != os.getppid() or row["ProcessId"] != own.get("ParentProcessId")
            or row["Name"].casefold() != "powershell.exe" or not row["CommandLine"]
            or type(row.get("ExecutablePath")) is not str
            or Path(row["ExecutablePath"]) != system_powershell()
            or type(row.get("CreationTicks")) is not int or type(own.get("CreationTicks")) is not int
            or not 0 < row["CreationTicks"] <= own["CreationTicks"]):
        return False
    argv = windows_argv(row["CommandLine"])
    if (len(argv) != 8 or [argv[1].casefold(), argv[2].casefold()] != ["-noprofile", "-file"]
            or [token.casefold() for token in argv[4:]] != ["-game", game.casefold(), "-run", run]):
        return False
    expected = Path(__file__).resolve().parents[1] / "scripts/Restore-SmokeSaves.ps1"
    try:
        return Path(argv[3]).resolve(strict=True) == expected
    except (OSError, ValueError):
        return False


def require_restore_scope(run, game, player_pid):
    own_pid = os.getpid()
    rows = windows_processes()
    require(type(rows) is list and all(
        type(row) is dict and type(row.get("ProcessId")) is int
        and 0 <= row["ProcessId"] <= 2**32 - 1 and type(row.get("Name")) is str and row["Name"]
        and "CommandLine" in row and (row["CommandLine"] is None or type(row["CommandLine"]) is str)
        for row in rows) and sum(row["ProcessId"] == own_pid for row in rows) == 1,
        "Save restore process scope unavailable")
    own = next(row for row in rows if row["ProcessId"] == own_pid)
    for row in rows:
        pid, name, command = row["ProcessId"], row["Name"].casefold(), row["CommandLine"]
        if pid == own_pid:
            continue
        launcher = re.fullmatch(r"(?:python(?:w|[0-9.]*)?|ugevr[.]controller|pwsh|powershell)[.]exe", name)
        require(pid != player_pid and name not in ("firewatch.exe", "outerwilds.exe")
                and not (launcher and (not command or run in command.casefold())
                         and not is_manual_restore_parent(row, own, run, game)),
                "Save restore process scope occupied or uncertain")


def account(game):
    seeds = Path(__file__).absolute().parents[1] / "evidence/world40-originals"
    return SaveIsolation(local_low(), seeds, game)


def main(action, game, run):
    if action in ("firewatch-disposable-preflight", "outer-wilds-disposable-preflight"):
        require(os.name == "nt", "Disposable profile preflight requires Windows")
        purpose = action.replace("-disposable-", "-disposable-profile-")
        return disposable_profile_preflight(purpose, game, run)
    require(os.name == "nt" and re.fullmatch("smoke-[0-9a-f]{32}", run), "Invalid smoke owner")
    require(action in ("preflight", "prepare", "restore") and game in FIXTURES, "Unknown smoke action or title")
    if action == "restore":
        with save_phase_mutex():
            player_pid = restore_proof(Path(__file__).absolute().parents[1] / "evidence" / run, game)
            require_restore_scope(run, game, player_pid)
            return account(game).restore(run)
    guard = account(game)
    if action == "preflight":
        guard.preflight()
        return dict(verified=True)
    return guard.prepare(run)


if __name__ == "__main__":
    try:
        print(json.dumps(main(*sys.argv[1:])))
    except (OSError, ValueError, KeyError, TypeError) as error:
        print(json.dumps(dict(error=str(error)[:240])))
        sys.exit(1)
