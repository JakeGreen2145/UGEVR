# Verify profile application

Use the [profile guide](profiles.md) to distinguish live settings from
settings applied at the next launch. Record the saved revision, the active
session and the acknowledged revision before applying an edit. Compare
saved, pending and effective values after the edit. A successful save alone
does not confirm that the player has applied the change.

Check the first stereo pair after startup, then repeat after a camera
replacement and a preset change. A rejected edit should leave the last
accepted calibration intact.

## Offline calibration checks

Build the release frontend and `tests/ManagedBoundary`, then run `python tests/test_session_calibration.py`. The offline fixture sends public configure requests to the managed pose owner with independent sample transforms and camera selection tokens. It checks that each adjustment changes only its reference, that height and origin remain intact through a replacement, and that a generic acknowledgment with the wrong calibration receipt is refused. The replacement's eye pose must move with its new camera anchor. The fixture does not run Unity or VR.
