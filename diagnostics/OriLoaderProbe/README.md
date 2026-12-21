# Ori retail IL2CPP D3D11 OpenVR probe

The stereo probe requires the exact Steam 1057090 build 5845748 and the
generated Unity 2018.4.24f1 CoreModule and Moon wrappers from its
BepInEx 6 pre.1 loader boot. Build against the generated assembly references with
`BuildStereo.ps1`. The script writes a fresh X: overlay and does not
launch a game.

Use `-ugevr-ori-stereo <fresh 32 lowercase hex nonce>` only inside an
admitted private `unityvrtest` OpenVR scope with owned process and save
isolation. The native Scene gate verifies the exact Steam app key
`steam.app.1057090` for the current PID and the original simulator
serial. The probe logs the active pipeline and camera inventory,
and requires the active Moon SRP asset. Each disabled private camera
requests an engine render. An owner-scoped Harmony hook observes the
original Moon view's typed pre/post calls and checks the camera, target,
matrices, view identity and Unity frame. A center pixel readback must
also show that Moon replaced a marker on that eye's target before the
probe submits the pair. Missing observations refuse submission.

The probe submits up to 30 distinct pairs, retains all eye textures
through OpenVR shutdown, removes its hook after native drain and
requests normal Unity exit. The center sample incurs synchronous
readback overhead. Qualification of stereo geometry, compositor mirror
output and external runtime teardown requires separate evidence.

## Retail run at `18b47ff6`

On an RTX 3080 using the isolated `unityvrtest` SteamVR driver, Ori
build 5845748 ran Unity 2018.4.24f1 with Moon SRP and D3D11. The
probe selected tagged `MainCamera` (instance 96996, scene -78) and
passed Scene admission for `steam.app.1057090`. The original plugin
log records 60 ordered eye witnesses, one per eye for each of 30
frames, and 30 accepted OpenVR pairs with both submit return codes
zero. It reported `DRAINED pairs=30 fps=39.11` with zero BepInEx
errors. The target witness is a center sample. Compositor mirror
output and stereo geometry remain unverified.

After the drain marker, the player exited with `0xC0000374`
(`-1073740940`). The wrapper exited 1 after 70.06 seconds. The Job
drained, no stray processes remained, and postflight verified both
local save roots and the Steam app cache were absent. The run
establishes accepted stereo submission and leaves clean player
teardown unresolved.

Original artifacts are retained outside the repository. SHA-256 of
the BepInEx log is
`2b84018bc3e2b8ba23306c65a51193de863f3d6d0e72a4468cd90430915e3e48`.
SHA-256 of the GPU runner receipt is
`1c31f3c8fddcb87779d1a62cdcce764af311f119eed87d90321d4e8cfb9cd3ce`.
