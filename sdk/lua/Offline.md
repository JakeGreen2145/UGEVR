# Offline Lua head-height example

The [action callback example](Actions.md) uses a separate explicit approval
and the local action SDK. Pose approval grants no action subscription.

From the repository root in a Visual Studio 2019 x64 Native Tools prompt with
Windows PowerShell and tar.exe, run

```bat
powershell -NoProfile -ExecutionPolicy Bypass -File sdk\lua\build.ps1 -Tests
build\LuaPose\pose.exe --off
build\LuaPose\pose.exe --startup demo sdk\lua\height.lua
build\LuaPose\pose.exe --manual demo sdk\lua\height.lua
```

Omit `-Tests` to build independently of the tests. The first build downloads
[Lua 5.4.8](https://www.lua.org/ftp/lua-5.4.8.tar.gz). For an offline build,
place the archive in `build/LuaPose/` beforehand. Every build checks the
[upstream SHA-256](https://www.lua.org/ftp/) pinned in build.ps1 before
extracting fresh sources. Replace a mismatched cache entry manually.
The executable links Lua core and lauxlib statically. Include the Lua copyright
and [MIT license](https://www.lua.org/license.html) from the archive's
doc/readme.html when redistributing. No unpublished assemblies are needed.

## Synthetic stereo fault isolation

`-Tests` builds and runs [stereo.exe](Stereo.cpp) with `--approved-fixture`.
The switch enables only fixed example chunks. Each subscription has its own
Lua state and pose publisher. One frame owner sends the same sample to both,
then uses one copied height for a pair of eye records 64 mm apart.

Each trace identifies the script, frame and protected callback nanoseconds.
Successful calls also report time spent on one explicit Lua GC step for that
state. Automatic collection during a call remains in callback time. The
combined soft limit is checked after both intervals. It cannot preempt a call
or guarantee frame latency. The instruction hook and heap cap remain active.

Three cases fault the first subscription on frame two with a Lua error,
an instruction overrun or a zero time allowance for deterministic expiry.
The failed subscription stays detached. Its peer must still deliver all five
pairs, including the fault frame. These are synthetic records without rendered
pixels, runtime scheduling, device input or access to user profiles.

## Activation and results

No arguments or `--off` leaves the client disabled. Startup explicitly opts in
before the first publication. Manual starts after a disabled sample. Each run
uses one operator-selected local script and one profile label. The label and
script basename allow 1–64 ASCII letters, digits, dots, underscores or hyphens,
excluding `.` and `..`. Neither label resolves a path. The host reads the specified
path directly. Select only trusted files. There is no profile discovery, package
activation, file watcher or saved consent.

The two synthetic poses yield 0 then 0.25 metres with height.lua. Output includes
profile/file, frame and the publisher's synchronous callback duration in ns.
The standalone native client compiles with the [public SDK](../README.md) and
Lua headers. Only the offline host includes PosePublisher. No managed bridge,
game, GPU, device, or runtime validation is involved.

## Script contract

Return one function from a text chunk. On ABI v1 pose-ready dispatch on the frame
owner, the function receives a zero-argument reader. Calling it returns x, y, z
in tracking metres and quaternion x, y, z, w. Keep copied numbers if needed.
A saved reader retains the original handle and expires on return. The callback
returns one finite number for display. Scripts cannot publish or mutate poses.

Only Lua language primitives are available. No standard libraries, module loader,
file, process, network, debug, coroutine or protected-call functions are opened.
Source is limited to 16 KiB, live Lua allocator requests to 256 KiB per state,
and chunk execution and each callback to separate 10,000 VM instruction hooks.
Parsing uses the source and heap bounds. The instruction counter does not meter
native work, garbage collection or elapsed time. These limits help with mistakes
in trusted scripts. They provide neither hostile-code isolation nor a real-time
deadline. Errors retain at most 255 bytes plus separate profile/file attribution.

## Lifetime and scope

Use Session on its constructing thread through destruction. Stop and reload
take the current session-local registration ticket. Reload first detaches the
old client and closes its state, then runs replacement source under the same
identity and pose generation. Failed replacement leaves the session disabled.
The host never exposes lifecycle calls to Lua. Dispatch is synchronous, stop
must succeed before destruction, and callback failure retires the state only
after publish returns. A newer generation retires the old registration and
requires explicit activation. Older generations and duplicate frames cannot
dispatch. Read result() only immediately after successful publication.

This covers a source-host slice of #54. Reload replaces Lua state in-process.
Restart to replace native code. Settings panels, persistence, reflection,
runtime profile integration, other phases and live performance remain open.
