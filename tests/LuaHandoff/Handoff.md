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

The runner builds the existing Lua client and production UnityVRRenderBridge,
runs the CPU WARP bridge contract and exercises five cases using the real
release controller CLI. It creates temporary stores under build. The Python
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
   and synchronously registers through LuaPose. There is no later path lookup.
   The host never calls another package operation inside the callback.
5. Each `sample` publishes one synthetic head pose. The first two results
   are 0 and 0.25 metres. Fresh Lua state gives the same pair after reload.
   `stop` detaches and cancels the current challenge. `quit` and EOF detach
   and close the host. A refused replacement leaves the slot empty.

Every attempt and stop rotates the host ID. Outstanding requests for an old
ID cannot authorize this host again or a later process. Revocation before
consumption blocks activation even after reselection of the same bytes.
Revocation does not asynchronously stop an already active client. The owner
must explicitly stop it. The test also checks replaced requests, changed ZIP
settings with identical script bytes, independently selected paths, mismatched
profile and build, and a valid controller approval for an unapproved script.

Use only a trusted local checkout, store and process channel. The challenge
binds one attempt in this controlled workflow. It provides no remote
attestation or publisher authentication. The game ID and synthetic build
are fixtures and establish no game compatibility.
