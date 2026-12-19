# Cooperative OpenXR button remaps

After binding, a cooperating player may call `OpenXRLocalInput.MapButtons(this, ...)` once before the first paired sample. Supply one to six `OpenXRLocalButtonMap` entries. A valid map replaces the default face-button assignments for that binding. Each entry must use a distinct source and a distinct single output. Omitting the setup call keeps the existing mapping.

The available inputs are the resolved left and right primary actions, trigger levels and squeeze levels on the supported Touch and Index pairs. `LeftTriggerClick` and `RightTriggerClick` derive a digital level from the corresponding normalized trigger. `LeftGrip` and `RightGrip` use normalized squeeze. These four scalar sources press at 0.8 and release below 0.6. The runtime binding determines which physical controls feed those logical inputs. Secondary buttons and hardware stick-click actions are unavailable in this snapshot and cannot be selected as sources.

The eight outputs are South, East, West, North, left and right stick click, and left and right shoulder. The stick-click and shoulder outputs are logical game buttons and can be assigned to any supported source. The recipient reads `OpenXRLocalEvent.GameButtons` and compares levels for edges. The existing `South`, `East` and `West` fields reflect those same outputs. Configured Confirm, D-pad and pause/select rules read the remapped levels. Analog trigger and stick output keep their existing behavior.

```csharp
input.MapButtons(this,
    new OpenXRLocalButtonMap(OpenXRLocalButtonSource.RightPrimary, OpenXRLocalGameButton.South),
    new OpenXRLocalButtonMap(OpenXRLocalButtonSource.LeftGrip, OpenXRLocalGameButton.LeftShoulder));
```

A malformed or unsupported input retires the binding and clears held levels through `Cancelled`. A cancellation must not trigger release-only gameplay. The player must select the map again on a new binding and wait for fresh neutral admission. Cached gamepad sources do not use this map.

`scripts/Test-OpenXRActionHost.ps1 -ConfirmOnly` runs all eight outputs on synthetic Touch and Index samples. It checks one transition per press and release, no extra transition on hold, a separate neutral cancellation, and fresh admission after a held reconnect. These traces cover the cooperative recipient and do not establish physical controller, Unity player or shipped-game consumption.
