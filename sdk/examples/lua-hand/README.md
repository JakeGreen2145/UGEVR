# Approved Lua hand follower

This offline P38 example feeds a trusted Lua callback from the existing
[cooperative rig](../UnityTrackedRig/README.md). It uses the private pose
publisher and managed Unity stand-ins. No device polling, runtime start,
scene scanning or game object discovery is involved.

The frame owner chooses one hand and supplies the exact script bytes and
an independently approved SHA-256. [HandFollower](HandFollower.cs) checks
a private copy before loading. A separate opt-in grants write access to one
additional authored leaf under the same rig root. The head and both grips
remain read-only here. Do not supply a game-owned transform.

[follow.lua](follow.lua) receives a single-use function, the approved
side, world position and quaternion. Calling the function requests that
the host copy this grip to the current leaf. Return 1 to commit a request
or 0 to decline without a request. The host checks the result, live rig
borrow and target again before writing. An error, mismatched return or
instruction timeout seals the script without committing the pending write.
The existing [Lua host](../../lua/Script.cpp) enforces its 16 KiB source,
256 KiB allocation and 10,000 instruction limits. It opens no libraries.
Use reviewed scripts only.

A retained function returns false in every later callback. The example
checks this inside Lua, including after object destruction. Losing the
leaf stops writes. The owner must disconnect the old ticket and explicitly
approve a replacement with a higher generation. Dispose on the owner thread
between callbacks to revoke the subscription and close the Lua state.
Disposal does not restore the previous transform.

From Windows PowerShell with the [rig prerequisites](../UnityTrackedRig/README.md)
and the pinned Lua source archive used by [build.ps1](../../lua/build.ps1),
review the exact bytes of the bundled Lua file and run
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File sdk/examples/lua-hand/run.ps1 -ApprovedSha256 <reviewed-digest>`.
The standalone build helper fetches the pinned archive if missing.
The harness also exercises fixed, in-memory negative scripts on both
.NET 3.5 and .NET 10. The example does not register with the injector
or prove live Unity object timing.
