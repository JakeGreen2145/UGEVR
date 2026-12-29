# UGEVR desktop user guide

[Project home](../README.md) · [Launch review](#3-review-and-launch) · [Profiles](#4-change-a-profile) · [Troubleshooting](#troubleshooting)

Windows and Linux share the **Library**, **Play** and **Profiles** views. Launch and session controls depend on the host and the selected player.

## 1. Prepare the game and runtime

Use a game you own that runs normally on the desktop. Close it and back up your saves. A copied installation can still write to your personal saves.

- **Windows** — Install the Visual C++ runtime and configure your VR runtime. Extract a trusted [Windows release](https://github.com/JakeGreen2145/UGEVR/releases) outside the game folder and open `controller/UGEVR.Frontend.exe`. The [self-contained release](development-distribution.md#windows-user-release) includes .NET 10.
- **Linux** — Install the Windows version of the game with Steam, select Proton and run the game once to initialize its prefix. Follow the [Linux setup instructions](linux-proton.md) to prepare your VR runtime and extract the correct package. Run `./bin/ugevr-steamos-app.sh`.

The app opens in a dedicated window or the default browser. Keep the local URL private. Use **Quit** to shut down the desktop host.

## 2. Choose the Unity player

The app opens in **Library**. Select a cover to check the game and open its detail screen. **Back to Library** returns to your search, filters and scroll position. Both platforms discover Steam games. Windows can also discover Epic, GOG and Xbox games.

If the game is missing, expand the manual entry below the library, paste the absolute path to the player and choose **Add Game**. Look for an executable beside a matching `*_Data` folder and `UnityPlayer.dll`. Avoid store shortcuts and launcher executables.

## 3. Review and launch

1. Check the executable, detected backend and setup details. **Re-check setup** repeats the checks without launching the game or installing files. Read any preflight messages before proceeding. Leave conflicting loaders intact and use a clean game installation instead.
2. On Windows, choose **Launch in VR** and review the profile and proposed temporary setup. Cancel if the game or destination is wrong. The [experimental IL2CPP route](installed-player-inspection.md#experimental-native-il2cpp-sessions) requires a matching native payload.
3. On Linux, check the Proton and VR runtime options before choosing **Launch in VR** for one session. UGEVR restores temporary files after exit. To launch from Steam in future, **Enable VR in Steam** installs files and edits Steam launch options. Read the [Proton guide](linux-proton.md) before making this persistent change.
4. Keep the package and game files in place. Submitted stereo pairs mean that the game reported frames. Check both eyes and head tracking on the headset before continuing.

## 4. Change a profile

On the game screen, choose **Default**, **Seated** (+15 cm) or **Standing** (−5 cm) under **Launch profile**. These use the original camera or saved camera positions 1 and 2. Custom offsets take precedence. **Comfort** saves turning and movement reference separately for each game. On Linux, use **Launch in VR** with OpenVR for those settings. Persistent Steam launches and OpenXR use their own configuration.

Choose **Stereo portal** under **Launch profile** to look through a world-locked 3D window. Its starting size is 1.8 × 1.0125 meters, two meters ahead. The same choice is available for Mono and IL2CPP games on supported OpenVR and OpenXR launch paths. Captured menus appear inside the window. Individual games still need a compatible camera and rendering APIs. Adjust the window under **Profiles → Runtime & Graphics** using the `Rendering.Portal` settings. Restart the game to apply changes. Switching back to a camera profile turns the portal off and keeps its saved dimensions.

In regular VR, captured menus start fixed in front of you. To have them move with your head, choose `head` for `Rendering.OverlayFollow`. Older installations may already have head-follow saved. Choose `fixed` to override it. Games that draw menus as scene geometry retain their own placement.

For additional settings, open **Profiles** and choose a category. Changes are saved per game. On Windows, **Review saved plan** checks which changes can be applied to a running session. Wait for the injector acknowledgment after approving a live change.

- **Render scale, near clip and spectator mode** require a restart. If rendering is too slow, try lowering render scale one step and compare the same scene after restarting.
- **Turning and movement reference** depend on compatible game input. For example, **Snap** changes turning in steps and **Head** makes movement relative to your view. These controls may be unavailable for the selected build.
- For shared ZIP import, conversion and component review, use the [console commands](console-frontend.md#review-a-shared-package). See [profile packages](profile-packages.md) and [personal calibration](profiles.md).

## 5. Recenter, stop and clean up

On Windows, choose **Recenter** while looking forward. Open **Session controls** for individual adjustments. **Turn off VR** leaves the game running. Use **Resume VR** when offered. **Agent Studio** connects to the active Windows session. Starting a provider can send game context and chat to that provider and incur charges. Review any eye capture before including it in a message.

Save your progress before choosing **Stop Session** or exiting the game normally. Wait for cleanup before moving files or starting another session. Temporary setup restores unchanged files it owns. A persistent installation has a [separate removal procedure](persistent-installation.md).

## Troubleshooting

| Symptom | Next step |
| --- | --- |
| Preflight refused | Correct the reported condition. Choose **Re-check** to inspect the game again. |
| Connected but no stereo | Check runtime readiness and the status on **Play**. A menu may use a different camera. Stop if either eye stays blank or tracking is wrong. |
| A VR command was cancelled | If offered, choose **Turn off VR to recover** before resuming. |
| Temporary setup needs recovery | Close the game. Keep the original session directory and deployment receipt. Follow [deployment recovery](session-deployment.md) before relaunching. Preserve any files changed outside UGEVR. |
| A problem persists | Use **Export support bundle** when available. Review the contents for private paths and follow the [reporting guide](../CONTRIBUTING.md#report-a-compatibility-problem). |

See [test results and limitations](software-status.md) for what has been verified with simulated headsets.
