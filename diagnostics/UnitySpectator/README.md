# Controlled desktop spectator readback (#57)

This standalone Unity 2019.4.31f1 Built-in Mono player calls the production
`SpectatorOutput.Present` directly at end of frame. The temporary project
includes the repository presenter and, when present, its sibling
`SpectatorSettings.cs`. It loads no game, injector plugins or VR runtime.

## Running and replaying

Use Windows, Unity 2019.4.31f1 with Windows standalone support, .NET 10 and
Python with NumPy. The default script compiles against Unity references and
exercises the independent RGB24 verifier with deliberate faults.

```powershell
dotnet run --project tests/Spectator -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-UnitySpectator.ps1
```

Only the exclusive player worker should add `-RunPlayer`. The runner creates a
fresh project, builds the scene, starts one windowed D3D11 player and checks
its receipts. Successful runs remove the generated project. Logs, hashes,
timings and bottom-up 640 by 480 RGB24 files remain under the printed
evidence directory. To recompute result.json without Unity, run
`python -B diagnostics/UnitySpectator/verify.py <evidence-directory>`.

Replay requires the recorded source, player and assembly hashes under the
same project path as the player log. It reports `currentSources` for an
exact byte match with the local presenter, optional settings, player probe
and editor builder. A historical pixel pass with `currentSources=false`
does not validate the current build. Line ending changes also affect this
flag. The live runner passes the fresh project separately and requires
the source match and a second hash of each build file before cleanup.
Historical replay reports `checkedBuildFiles=false` because those binaries
are no longer present. Recorded hashes alone cannot authenticate the run.

## Measurement

Each frame starts with a different solid camera clear. ReadPixels samples
the primary backbuffer before and after presentation. An unrelated render
target is active on entry. The player checks target and GL.sRGBWrite
restoration before selecting the backbuffer for the second read.
The marker textures encode eye in red, column in green and row in blue.
Point filtering keeps each marker flat. Replay compares every channel to a
fixed geometry model, allowing one code value for rounding. Off additionally
requires byte-identical before and after images. The normal camera must also
repaint the next frame correctly.

For a 12 by 12 source, scaling to 640 square removes 80 pixels at each
vertical edge. A 24 by 12 source scales to 960 by 480 and loses 160 pixels
per side. UpsideDown reverses the visible rows. Replay rejects wrong eye
colors, a vertical flip, a one-pixel shift along either crop axis, stale Off
content and truncation.

## Recorded observation

One run at main base `ed2bd17` used Gamma color space and D3D11.
Local evidence directory `unity-spectator-82e116cb9b3943858982c895070639dc`
contains editor.log, player.log, hashes.json, run.json, result.json and
12 raw captures. Build took 18.620 s, player 5.377 s and independent
pixel replay 0.060 s with Python already loaded. The player exited 0.
All 12 images had maximum channel error zero.

| Unity frame | Eye | Orientation | Source | After RGB24 SHA-256 prefix |
| --- | --- | --- | --- | --- |
| 2 | Off | Upright | 12 by 12 | e22a0b5e214a7600 |
| 3 | Left | Upright | 12 by 12 | ba92862fc61ec2be |
| 4 | Right | UpsideDown | 12 by 12 | 54f47274538d2e95 |
| 5 | Left | UpsideDown | 24 by 12 | 185de7e854270e45 |
| 6 | Right | Upright | 24 by 12 | 8cd955e6eecbca78 |
| 7 | Off | Upright | 24 by 12 | 0c2d9779e1c4897b |

Presenter source SHA-256 was
`6A118B9AE1D3AD7CD5CC82A6C7E61FC157A9F666569EBDEB16BCD6751ED9A00D`.
Assembly-CSharp.dll SHA-256 was
`215A40BA6AF54CA46410FD7948BFA05E8EBF99B3F248FE6579AD5CBF9FA0A62A`.
On disposable copies replay also rejected a false restoration flag,
a repeated frame number, a failed shutdown, a swapped eye and a stale final
Off image.

Coordinator replay matched all 12 RGB24 files. The recorded presenter matched
the Windows checkout of `ed2bd17`. The two recorded harness source files
matched the original worker files byte for byte and the integrated files
after line-ending normalization. The current checkout uses a separate
settings source. The verifier keeps exact byte comparisons and reports
this result as historical. The removed player binaries were not rehashed.

The measurement ends at the Unity backbuffer immediately after Present.
It leaves OS presentation, later overlays, streaming, game UI and pointer
behavior, profile activation, other color spaces and headset delivery open.
