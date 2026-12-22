"""Atomic Win32 Job assignment and process identity for isolated fixtures."""
from __future__ import annotations

import ctypes as c
from ctypes import wintypes as w
from datetime import datetime, timedelta, timezone
import os
from pathlib import Path
import subprocess

PROC_THREAD_ATTRIBUTE_JOB_LIST = 0x0002000D
PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002
EXTENDED_STARTUPINFO_PRESENT = 0x00080000
JOB_OBJECT_BASIC_ACCOUNTING_INFO = 1
JOB_OBJECT_BASIC_PROCESS_ID_LIST = 3
WAIT_OBJECT_0 = 0x00000000
WAIT_TIMEOUT = 0x00000102
TH32CS_SNAPPROCESS = 0x00000002
ERROR_NO_MORE_FILES = 18
INVALID_HANDLE_VALUE = c.c_void_p(-1).value


class ProcessEntry(c.Structure):
    _fields_ = [
        ("dwSize", w.DWORD),
        ("cntUsage", w.DWORD),
        ("th32ProcessID", w.DWORD),
        ("th32DefaultHeapID", c.c_size_t),
        ("th32ModuleID", w.DWORD),
        ("cntThreads", w.DWORD),
        ("th32ParentProcessID", w.DWORD),
        ("pcPriClassBase", w.LONG),
        ("dwFlags", w.DWORD),
        ("szExeFile", w.WCHAR * 260),
    ]


def process_snapshot() -> list[tuple[str, int]]:
    """Return a complete Toolhelp process snapshot or raise on inventory failure."""
    dll = c.WinDLL("kernel32", use_last_error=True)
    snapshot = dll.CreateToolhelp32Snapshot
    snapshot.argtypes = (w.DWORD, w.DWORD)
    snapshot.restype = w.HANDLE
    first, next_entry = dll.Process32FirstW, dll.Process32NextW
    for read in (first, next_entry):
        read.argtypes = (w.HANDLE, c.POINTER(ProcessEntry))
        read.restype = w.BOOL
    close = dll.CloseHandle
    close.argtypes = (w.HANDLE,)
    close.restype = w.BOOL

    handle = snapshot(TH32CS_SNAPPROCESS, 0)
    if handle == INVALID_HANDLE_VALUE:
        raise c.WinError(c.get_last_error())

    try:
        entry = ProcessEntry()
        entry.dwSize = c.sizeof(entry)
        if not first(handle, c.byref(entry)):
            raise c.WinError(c.get_last_error())
        rows = [(entry.szExeFile.lower(), entry.th32ProcessID)]
        while next_entry(handle, c.byref(entry)):
            rows.append((entry.szExeFile.lower(), entry.th32ProcessID))
        error = c.get_last_error()
        if error != ERROR_NO_MORE_FILES:
            raise c.WinError(error)
        return rows
    finally:
        close(handle)


class StartupInfo(c.Structure):
    _fields_ = [
        ("cb", w.DWORD),
        ("lpReserved", w.LPWSTR),
        ("lpDesktop", w.LPWSTR),
        ("lpTitle", w.LPWSTR),
        ("dwX", w.DWORD),
        ("dwY", w.DWORD),
        ("dwXSize", w.DWORD),
        ("dwYSize", w.DWORD),
        ("dwXCountChars", w.DWORD),
        ("dwYCountChars", w.DWORD),
        ("dwFillAttribute", w.DWORD),
        ("dwFlags", w.DWORD),
        ("wShowWindow", w.WORD),
        ("cbReserved2", w.WORD),
        ("lpReserved2", w.LPVOID),
        ("hStdInput", w.HANDLE),
        ("hStdOutput", w.HANDLE),
        ("hStdError", w.HANDLE),
    ]


class StartupInfoEx(c.Structure):
    _fields_ = [
        ("StartupInfo", StartupInfo),
        ("lpAttributeList", w.LPVOID),
    ]


class ProcessInformation(c.Structure):
    _fields_ = [
        ("hProcess", w.HANDLE),
        ("hThread", w.HANDLE),
        ("dwProcessId", w.DWORD),
        ("dwThreadId", w.DWORD),
    ]


class BasicAccountingInformation(c.Structure):
    _fields_ = [
        ("TotalUserTime", c.c_longlong),
        ("TotalKernelTime", c.c_longlong),
        ("ThisPeriodTotalUserTime", c.c_longlong),
        ("ThisPeriodTotalKernelTime", c.c_longlong),
        ("TotalPageFaultCount", w.DWORD),
        ("TotalProcesses", w.DWORD),
        ("ActiveProcesses", w.DWORD),
        ("TotalTerminatedProcesses", w.DWORD),
    ]


class Win32JobRunner:
    def __init__(self) -> None:
        if os.name != "nt" or c.sizeof(c.c_void_p) != 8:
            raise RuntimeError("run_job_phase.py requires 64-bit Windows")
        dll = c.WinDLL("kernel32", use_last_error=True)

        def bind(name: str, restype, *argtypes):
            fn = getattr(dll, name)
            fn.argtypes = argtypes
            fn.restype = restype
            return fn

        self.CreateJobObjectW = bind("CreateJobObjectW", w.HANDLE, w.LPVOID, w.LPCWSTR)
        self.QueryInformationJobObject = bind(
            "QueryInformationJobObject", w.BOOL, w.HANDLE, c.c_int, w.LPVOID, w.DWORD, w.LPVOID
        )
        self.TerminateJobObject = bind("TerminateJobObject", w.BOOL, w.HANDLE, w.UINT)
        self.IsProcessInJob = bind("IsProcessInJob", w.BOOL, w.HANDLE, w.HANDLE, c.POINTER(w.BOOL))
        self.InitializeProcThreadAttributeList = bind(
            "InitializeProcThreadAttributeList",
            w.BOOL,
            w.LPVOID,
            w.DWORD,
            w.DWORD,
            c.POINTER(c.c_size_t),
        )
        self.UpdateProcThreadAttribute = bind(
            "UpdateProcThreadAttribute",
            w.BOOL,
            w.LPVOID,
            w.DWORD,
            c.c_size_t,
            w.LPVOID,
            c.c_size_t,
            w.LPVOID,
            w.LPVOID,
        )
        self.DeleteProcThreadAttributeList = bind(
            "DeleteProcThreadAttributeList", None, w.LPVOID
        )
        self.CreateProcessW = bind(
            "CreateProcessW",
            w.BOOL,
            w.LPCWSTR,
            w.LPWSTR,
            w.LPVOID,
            w.LPVOID,
            w.BOOL,
            w.DWORD,
            w.LPVOID,
            w.LPCWSTR,
            c.POINTER(StartupInfoEx),
            c.POINTER(ProcessInformation),
        )
        self.WaitForSingleObject = bind("WaitForSingleObject", w.DWORD, w.HANDLE, w.DWORD)
        self.GetExitCodeProcess = bind("GetExitCodeProcess", w.BOOL, w.HANDLE, c.POINTER(w.DWORD))
        self.CloseHandle = bind("CloseHandle", w.BOOL, w.HANDLE)
        self.QueryFullProcessImageNameW = bind(
            "QueryFullProcessImageNameW", w.BOOL, w.HANDLE, w.DWORD, w.LPWSTR, c.POINTER(w.DWORD)
        )
        self.GetProcessTimes = bind(
            "GetProcessTimes",
            w.BOOL,
            w.HANDLE,
            c.POINTER(w.FILETIME),
            c.POINTER(w.FILETIME),
            c.POINTER(w.FILETIME),
            c.POINTER(w.FILETIME),
        )

    @staticmethod
    def _check(ok: bool) -> None:
        if not ok:
            raise c.WinError(c.get_last_error())

    def create_job(self) -> int:
        job = self.CreateJobObjectW(None, None)
        if not job:
            raise c.WinError(c.get_last_error())
        return job

    def accounting(self, job: int) -> dict:
        acc = BasicAccountingInformation()
        self._check(
            bool(
                self.QueryInformationJobObject(
                    job, JOB_OBJECT_BASIC_ACCOUNTING_INFO, c.byref(acc), c.sizeof(acc), None
                )
            )
        )
        pids: list[int] = []
        count = 64
        while count <= 4096:
            buf = (c.c_uint64 * (count + 1))()
            if self.QueryInformationJobObject(
                job, JOB_OBJECT_BASIC_PROCESS_ID_LIST, buf, c.sizeof(buf), None
            ):
                listed = int(buf[0] >> 32)
                pids = [int(buf[i + 1]) for i in range(listed)]
                break
            err = c.get_last_error()
            if err != 234:  # ERROR_MORE_DATA
                raise c.WinError(err)
            count *= 2
        return {
            "active": int(acc.ActiveProcesses),
            "total": int(acc.TotalProcesses),
            "terminated": int(acc.TotalTerminatedProcesses),
            "pids": pids,
        }

    def query_image(self, process_handle: int) -> str:
        size = w.DWORD(1024)
        buf = c.create_unicode_buffer(size.value)
        self._check(bool(self.QueryFullProcessImageNameW(process_handle, 0, buf, c.byref(size))))
        return buf.value

    def query_creation_filetime(self, process_handle: int) -> int:
        creation = w.FILETIME()
        exit_ft = w.FILETIME()
        kernel = w.FILETIME()
        user = w.FILETIME()
        self._check(
            bool(
                self.GetProcessTimes(
                    process_handle,
                    c.byref(creation),
                    c.byref(exit_ft),
                    c.byref(kernel),
                    c.byref(user),
                )
            )
        )
        return (int(creation.dwHighDateTime) << 32) | int(creation.dwLowDateTime)

    def query_creation_utc(self, process_handle: int) -> str:
        us = (self.query_creation_filetime(process_handle) - 116444736000000000) // 10
        dt = datetime(1970, 1, 1, tzinfo=timezone.utc) + timedelta(microseconds=us)
        return dt.isoformat()

    def is_in_job(self, process_handle: int, job: int) -> bool:
        out = w.BOOL()
        self._check(bool(self.IsProcessInJob(process_handle, job, c.byref(out))))
        return bool(out.value)

    def launch(self, job: int, argv: list[str], cwd: Path, *, inherited: tuple[int, ...] = ()) -> tuple[int, int]:
        exe = str(Path(argv[0]).resolve())
        cmdline = subprocess.list2cmdline(argv)

        attr_size = c.c_size_t(0)
        attributes = 2 if inherited else 1
        self.InitializeProcThreadAttributeList(None, attributes, 0, c.byref(attr_size))
        attr_buf = c.create_string_buffer(attr_size.value)
        self._check(
            bool(self.InitializeProcThreadAttributeList(attr_buf, attributes, 0, c.byref(attr_size)))
        )
        try:
            job_arr = (w.HANDLE * 1)(job)
            self._check(
                bool(
                    self.UpdateProcThreadAttribute(
                        attr_buf,
                        0,
                        PROC_THREAD_ATTRIBUTE_JOB_LIST,
                        job_arr,
                        c.sizeof(job_arr),
                        None,
                        None,
                    )
                )
            )
            if inherited:
                handles = (w.HANDLE * len(inherited))(*inherited)
                self._check(bool(self.UpdateProcThreadAttribute(
                    attr_buf, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, c.sizeof(handles), None, None
                )))
            si = StartupInfoEx()
            si.StartupInfo.cb = c.sizeof(StartupInfoEx)
            si.lpAttributeList = c.addressof(attr_buf)
            pi = ProcessInformation()
            cmd_buf = c.create_unicode_buffer(cmdline)
            self._check(
                bool(
                    self.CreateProcessW(
                        exe,
                        cmd_buf,
                        None,
                        None,
                        bool(inherited),
                        EXTENDED_STARTUPINFO_PRESENT,
                        None,
                        str(cwd),
                        c.byref(si),
                        c.byref(pi),
                    )
                )
            )
            self.CloseHandle(pi.hThread)
            return int(pi.hProcess), int(pi.dwProcessId)
        finally:
            self.DeleteProcThreadAttributeList(attr_buf)
