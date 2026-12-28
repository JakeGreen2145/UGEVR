# S1 screen UI findings

Original source review at `99790f8`. [UI defect #32](https://github.com/JakeGreen2145/UGEVR/issues/32) and [physical gameplay gate #30](https://github.com/JakeGreen2145/UGEVR/issues/30) remain open.

## Firewatch pause panel

On 2026-12-17, the [focused simulator route](simulator-feedback.md) used the `f8433d1` distribution, canted eyes, 1.25 scale and the observed menu preset. The local run `smoke-cb51136d9c44484181c3112a97884007` captured walking (4084), Pause (4513) and unpause (4883). All six 1565-square final images matched the submitted textures. The owned 3840 × 2160 game window was sampled separately at each checkpoint, with the same session, process and acknowledged revision. These window samples are adjacent in time to the eye captures.

Two effects were distinguishable.

- The uncropped UI pass contained 137,806 solid black pixels on the left and 137,803 on the right that the panel copy excluded at each checkpoint. The original scene remained outside the panel. Neither final eye contained a solid black pixel at any checkpoint.
- The pause menu darkened the scene inside the projected panel. The game window also dimmed during Pause. Across ten horizontal sections of the central 70% of the panel, at least 94% of sampled pixels darkened in every RGB channel. The largest difference in coverage between either eye and either desktop comparison was 0.75 percentage points. Gold highlights appeared during Pause in both eyes and disappeared on unpause.

The evidence supports keeping the pause backdrop and the existing panel crop. Coverage measures the area affected, not identical brightness or physical readability. Identifying the exact child responsible for the excluded strips would require a draw-level observation of the uncropped UI target. No runtime change is justified by this capture.

## Firewatch elevator reticle

In simulated run `smoke-d533ab33c99f4628890c7364026ee587` on `da61514`, the desktop walk image and both eyes at frame 4296 showed a white aiming ring and the interaction prompt. Neither eye showed exposed arms or a large dark circle in that view. Comparing the same frame before and after the UI pass put the ring at the projected panel center in each eye. These observations do not identify the earlier left-only circle or establish physical visibility.

The [pause comparison](../diagnostics/verify_firewatch_panel.py) checks both eyes during walking and after unpause. For this 1565-square fixture, it counts pixels that brighten by more than 30 in every RGB channel within nine pixels of the projected center along each axis. It requires 32–80 such pixels, all at radii of 4–7 pixels and distributed across all four quadrants. The smoke report records left and right counts in `reticlePixels`. Across eight saved runs, all 32 eye images passed with 51–53 pixels each. The reticle check alone took 1.77 seconds for the batch. The complete pause check also requires matching submitted bitmaps.

## What the evidence establishes

- Firewatch used active [ScreenSpaceOverlay roots](https://github.com/JakeGreen2145/UGEVR/issues/32#issuecomment-6158314193). The [separate UI pass](../src/Injector.cs#L592-L603) renders selected overlays after each game eye when isolation is enabled. It produced [readable narrative text with background effects retained](https://github.com/JakeGreen2145/UGEVR/issues/32#issuecomment-6158939784). A later [title capture](https://github.com/JakeGreen2145/UGEVR/issues/32#issuecomment-6222460617) showed both host eyes and both Frame panels, with cropping and contrast limitations.
- In [Firewatch gameplay on 98317d6](https://github.com/JakeGreen2145/UGEVR/issues/32#issuecomment-6225399506), both baseline eyes showed two black strips, a dark circular region and exposed arms. The left also showed a white circle. Projected geometry implicates off-viewport children of `BlackBars` as candidates for the strips. The capture lacked child and pass-specific evidence. The circles and arms need independent attribution.
- [Outer Wilds probes](physical-probes.md#remaining-gate) showed campfire prompts returning after cancel. That focused result leaves the same-distribution comparison outstanding. Separately, [Firewatch input stopped before timed gameplay](https://github.com/JakeGreen2145/UGEVR/issues/30#issuecomment-6226170048) during Rewired joystick inspection. No qualifying gameplay time was recorded.

## Recommended checks

The [packaged simulator follow-up](simulated-openvr-regression.md#packaged-follow-up-with-retained-game-tilt) removed both Firewatch strips in the sampled scene by restricting the isolated UI copy. The [same-frame comparison](simulated-openvr-regression.md#same-frame-firewatch-ui-isolation-on-panel53-2026-12-17) located both bands in the isolated UI pass on eight gameplay pairs. The submitted eyes preserved the pre-UI scene outside the panel. The individual draw and physical display result remain unverified.

1. Repeat the affected Firewatch view with overlay capture and `Diagnostics.CaptureImages`, `CaptureNativeUiState` and `CaptureUiGraphicDetails` enabled. Queue `capture-request` before the pair. Check admission, dropped rows, unsupported getters and phase omissions before interpreting missing entries. Detail limits are 64 renderers per root and 256 total. See [configuration](../src/Injector.cs#L110-L113), [admission](../src/CaptureRequestAdmission.cs#L13-L20) and [limits](../src/NativeUiGraphicDiagnostics.cs#L14).
2. Project child corners into each eye and compare strip boundaries with the original panel edges. Compare cull, clipping, alpha and material identities before borrowing, after game and UI passes, and after restoration. [These samples cannot identify a draw](native-ui-state-diagnostic.md). If ambiguous, obtain matched pixels immediately before and after the isolated UI pass. Investigate artifacts already present in the game pass separately, including body geometry and temporal effects. Keep guards intact. The [clipping experiment](ui-panel-clipping-experiment.md) refused an inactive descendant before a crop comparison.
3. On one final distribution, verify readable menus, prompts, pause and narrative where applicable in both host eyes and Frame screenshots. Check flat head-following placement, world-space UI, desktop controls and restoration across scene/camera changes, failure and disable/re-enable. Keep private captures local per [#32](https://github.com/JakeGreen2145/UGEVR/issues/32). For [#30](https://github.com/JakeGreen2145/UGEVR/issues/30), separately record three fresh launches and 3–5 minutes of gameplay per game, causal input and release, all tracking axes, recenter, desktop view, exact builds, settings, fallbacks and timing.
