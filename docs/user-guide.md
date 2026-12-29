# UGEVR user guide for Windows

[Project home](../README.md) · [Launch review](#3-review-and-launch) · [Profiles](#4-change-a-profile) · [Troubleshooting](#troubleshooting)

This guide takes you from an extracted Windows x64 package to a first stereo session and back to the original game installation. The screenshots show the Windows app with fictional games and a sample inspection result.

## 1. Prepare the game and runtime

- Start with a game you own that runs normally on the desktop. Close it, back up its saves and use a separate save profile for testing. A copied installation can still write to your personal saves.
- Install the x64 Visual C++ runtime and configure your VR runtime. For a 32-bit IL2CPP game, also install the x86 Visual C++ runtime and check that your VR runtime supports 32-bit applications. For the most exercised route, start SteamVR and check that it recognizes the headset.
- Extract the entire Windows x64 ZIP from [Releases](https://github.com/JakeGreen2145/UGEVR/releases) to a writable folder outside the game. If there is no suitable ZIP, use the [package build instructions](development-distribution.md#windows-user-release). The self-contained ZIP includes the .NET 10 Desktop Runtime. A framework-dependent build requires that runtime separately.
- Start `controller\UGEVR.Frontend.exe` from the extracted folder. Keep the other files alongside it until the session ends. For standalone Steam Frame use the [SteamOS guide](steam-frame.md).

## 2. Choose the Unity player

![Library with search, store filters, Add game and sample Steam tiles](images/desktop-library.png)

In **Library**, search by name or filter by store. Hover over a cover or focus it with the keyboard to see the game title, store and status. Select a cover to open **Play** and inspect the game without launching it.

From **Play** or **Profiles**, choose **← Back to library**, press **Alt+Left** or press **Esc**. The library keeps your search, store filter and scroll position.

If the game is missing, choose **Add game** and select the actual player, for example `Example.exe` beside `Example_Data` and `UnityPlayer.dll`. Avoid store shortcuts and launcher executables.

| Status | What to do |
| --- | --- |
| Detected | Select the tile so UGEVR can inspect the files. |
| Ready for review | Open **Details** to confirm the executable and adapter. Runtime support still needs a launch check. |
| Needs attention | Read the reason in **Details**. Check the path, file permissions and installed loader before retrying. |

A Mono candidate uses the managed injector. The [experimental IL2CPP route](installed-player-inspection.md#experimental-native-il2cpp-sessions) requires an eligible build and a matching native payload. The desktop launcher requests D3D11 for that route. Keep conflicting loaders intact and try a clean installation instead.

## 3. Review and launch

![Play screen with Launch in VR, Details, profile selection, turning and movement options](images/desktop-play.png)

1. Start with **Personal + defaults** and leave the comfort options at **Game default**. Choose **View settings** to see what the selected profile supplies.
2. Select **Launch in VR**. Check the game, profile and runtime in the review. Use **Show Details** to inspect paths and temporary setup. Cancel if the selected build or destination is wrong.
3. For temporary deployment, confirm **Set up and launch in VR**. A prepared installation can offer **Launch in VR** instead. Leave the package and game files in place while playing.
4. Watch the session bar. **VR connected** means the runtime is ready and waiting for stereo submissions. **VR rendering** means the active session has reported a submitted pair. Check that both eyes display the correct view and that head movement is comfortable before continuing.

## 4. Change a profile

![Profiles showing the selected launch profile, editing tools and live and restart-only settings](images/desktop-profiles.png)

Open **Profiles** for the selected game. Choose **Add alternate** to try a separate setup, then **Edit profile**. Use **Review** to check the values and select the intended **Launch profile** before the next run.

On **Play**, you can also choose **Edit profile…** from **Launch profile**, even with only one profile. When you see **Game controls input** in place of the turning and movement menus, UGEVR hasn't verified motion control support for that build.

- **World scale, camera slot and tilt** can be live settings. Wait for confirmation from the running game. A saved value alone applies to a future launch.
- **Render scale, near clip and spectator mode** require a restart. If rendering is too slow, try lowering render scale one step and compare the same scene after restarting.
- **Turning and movement reference** depend on compatible game input. For example, **Snap** changes turning in steps and **Head** makes movement relative to your view. These controls may be unavailable for the selected build.
- **Import ZIP** opens a package for review. Check its target build and proposed changes. Use **Export shared** for shareable settings. See [profile packages](profile-packages.md) and [personal calibration](profiles.md).

## 5. Recenter, stop and clean up

Use **Recenter** while looking forward. When available, **Session controls** offers more specific adjustments such as height and yaw. On the legacy Unity keyboard path, F8 toggles VR and F9 requests recentering.

**Turn off VR** leaves the game running. Use **Resume VR** when offered. **Stop** requests that the game exit, so save your progress first. You can also exit normally from the game.

Wait for cleanup before moving files or starting another session. Temporary setup restores unchanged files it owns. A persistent installation has a [separate removal procedure](persistent-installation.md).

## Troubleshooting

| Symptom | Next step |
| --- | --- |
| Preflight refused | Correct the reported condition. **Retry preflight** inspects the game again and opens a fresh review. |
| Connected but no stereo | Check runtime readiness and **Details**. A menu may use a different camera. Stop if either eye stays blank or tracking is wrong. |
| A VR command was cancelled | If offered, choose **Turn VR off to recover** before resuming. |
| Temporary setup needs recovery | Close the game. Keep the original session directory and deployment receipt. Follow [deployment recovery](session-deployment.md) before relaunching. Preserve any files changed outside UGEVR. |
| A problem persists | Use **Export support bundle** when available. Review the contents for private paths and follow the [reporting guide](../CONTRIBUTING.md#report-a-compatibility-problem). |

See [test results and limitations](software-status.md) for what has been verified with simulated headsets.
