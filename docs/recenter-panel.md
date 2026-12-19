# Fixed recenter panel

The #49 panel is a tracking-space input model. The [Unity texture renderer](../tests/RecenterPanelTexture/README.md) supplies the two buttons and their hover and press states. The model has no automatic activation, stereo presentation or game event adapter. It uses the injector's existing PoseCommands shortcut so a request expires in 250 ms, loses eligibility on focus loss and uses the latest valid head when applied. It refuses to overwrite a pending shortcut.

Open with a trusted head pose in meters, a positive tracking generation and a positive identifier for one owned controller. The panel stays one meter along the opening head's forward direction with its original orientation. Draw the 600 by 200 texture on a 0.6 by 0.2 meter quad. Pixel coordinates start at top left. AtPixel defines both button regions and their inactive margins.

Supply current aim poses in the same space with +Z forward, a monotonic clock in seconds, and consecutive frame numbers starting immediately after opening. Pass eligible only when the session permits shortcuts and owns the pointer with valid tracking and focus. Close explicitly on disable, missing input or origin change. Never forward the same press to gameplay. Reopening requires a neutral sample before pressing. Releasing over the same uninterrupted target closes the panel and requests recenter or dismissal. A returned Recenter denotes a queued request. Only successful ApplyShortcut establishes a tracking change.

Run `dotnet run --project tests/ManagedBoundary -- --session-checks` for controlled ray, capture, rejection and tracking behavior. This leaves visual presentation, input ownership, game interaction, shared settings, follow and wrist modes, the five-profile matrix and physical readability open.
