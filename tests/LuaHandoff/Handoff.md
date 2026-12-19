# Controlled package approval through the Lua pose bridge

This offline Windows x64 fixture joins the [controller's one-use request](../../docs/profile-packages.md)
to the [trusted Lua adapter](../../sdk/lua/Injector.md). It is a desktop test
consumer only. It does not register a package loader, launch Unity or initialize
VR. The host loads the repository-built bridge and adapter from its own output.
It never extracts or loads a packaged native or managed binary.

## Run

Use the .NET 10 SDK, Windows SDK, Visual C++ x64 tools, Python 3 and the
[pinned Lua archive](../../sdk/lua/Offline.md). From the repository root run

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests/LuaHandoff/run.ps1
```

The runner builds the existing Lua client and production UnityVRRenderBridge
and exercises the real release controller CLI without a graphics device.
It creates temporary stores under build. The Python
driver plays the role of the operator only in this controlled test.

## What grants an attempt

1. The CLI exports the reviewed [height example](../../sdk/lua/height.lua)
   and selects its Lua component at a specific archive path. This alone cannot
   start the script.
2. LuaHandoff.exe takes the fixture store root and archive as its two arguments.
   The controlled identity is game `steam:383870`, a synthetic build of 64
   lowercase a characters and profile `f683aa26-63e1-42ee-bc27-d6c3b41bc61d`.
   The process prints a fresh `host` ID derived from its assembly digest and
   32 random bytes. The caller cannot supply this ID to the host.
3. Pass that ID to `profile inspect-lua-request`. Review the exact ZIP and
   script hashes, then issue the request using the returned plan SHA-256.
   The host still waits for `approve <request_id>` on stdin. A running client
   requires `reload <request_id>` and a newly reviewed request.
4. The controller spends a matching request and rechecks selection, revision,
   scope and raw bytes under its lease. Before releasing the lease the host
   checks the raw component digest against its own reviewed LF and CRLF pins
   and synchronously registers through LuaPose. Only those exact bytes run.
   The host never calls another package operation inside the callback.
5. Each `sample` publishes one synthetic head pose. The first two results
   are 0 and 0.25 metres. Fresh Lua state gives the same pair after reload.
   `stop` detaches and cancels the current challenge. `quit` and EOF detach
   and close the host. A refused replacement leaves the slot empty.

Every attempt and stop rotates the host ID. Outstanding requests for an old
ID cannot authorize this host again or a later process. Revocation before
consumption blocks activation even after reselection of the same bytes.

## Active revocation

The owner guards each `sample` and `save` command with the receipt from
`ConsumeTracked`. It reopens the package on that thread before publication,
outside the native pose callback. The controller compares the full original
plan, including exact ZIP bytes, selection revision and revocation generation.
Reselecting A after B or after revocation cannot restore the old receipt.
Issuing a pending request alone does not replace a running selection.

The controller holds the store lease through the synchronous operation.
The test-only `hold` command pauses an admitted sample until `resume`. A
concurrent revoke then fails to acquire the lease and must be retried after
delivery. If revocation committed first, the next command detaches before
publishing or saving. Missing or malformed archives, changed identity and
lock contention also retire the client. The host verifies the slot is empty,
rejects stale reads and writes, and rotates the challenge. Restoring the file
or releasing the lock cannot restart delivery. Idle clients are checked at
the next command, with no watcher or asynchronous interruption.

The driver provisions a trusted settings directory under `lua-settings` keyed
by uppercase SHA-256 of the UTF-8 absolute archive path. The adapter also
checks profile, script name and source digest. The `save` command toggles
the example's invert setting to exercise guarded persistence. The pinned
height script ignores this value. Two simultaneous hosts exercise distinct
selected paths to the same hard-linked ZIP and separate game scope.
The lease orders cooperating controller operations only. It cannot prevent
out-of-band filesystem writes or detect transient edits restored between checks.

Use only a trusted local checkout, store and process channel. The challenge
binds one attempt in this controlled workflow. It provides no remote
attestation or publisher authentication. The game ID and synthetic build
are fixtures and establish no game compatibility.
