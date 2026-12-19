# View a retained frame and pose timeline

Use the [simulator Python dependencies](simulator-feedback.md) and existing
simulator smoke evidence. Choose one or more retained smoke run names and a
fresh local HTML path.

    python -m diagnostics.retained_timeline --evidence evidence --run <smoke-run-name> --run <another-smoke-run-name> --output timeline.html

Open the HTML file locally. Switch runs, filter the table by source or runtime
generation, and select a row to inspect its frame identifiers and recorded
values. E marks a lifecycle event and P marks a pose capture. The flagged
filter includes anomalies, timing gaps and observations with no clock join.

The session axis includes audited event-ring entries and captures whose
correlation metadata matches the run ID, process, adapter module and stopwatch
identity. Inspect head position and quaternion from the capture, together
with the Unity frames for pose request and rendering. An earlier Unity pose
request is a scheduling observation. It cannot establish the age of the
tracking sample. Legacy captures retain their own frame labels in the table.

CPU wall observations and per-eye GPU intervals come from PAIR_WALL and EYE_GPU
records in retained process stdout, when present. They keep the generation and
frame recorded on each log line. CPU wall intervals can include scheduling
and submit acknowledgement waits. Compositor probes display the compositor's
own frame index, render GPU duration, client interval and reported dropped
frames. The viewer checks their renderer and focus PID and flags stale, repeated
or invalid samples. It never joins compositor indices or log timings to
stopwatch observations. Zero compositor timing is flagged.

Timeline ring overwrites, write failures and missing sources are shown above
the plot. The ring records checkpoints, and pose captures cover selected
frames. Gaps between checkpoints and captures cannot establish frame drops.
The report includes metadata from capture receipts. Pixel evidence and
compositor history series have separate replay tools.

The generator reads retained evidence without changing it. The HTML uses no
server or external resources and includes only selected numeric fields and
known labels. Keep it local because it contains captured pose values.
Run the focused checks with:

    python -m unittest discover -s tests -p test_retained_timeline.py

## Check a known stereo delay offline

Run the managed projection controls from the repository root.

    dotnet run --project tests/ManagedBoundary -c Release -- --eye-controls

[DelayedStereoChecks](../tests/ManagedBoundary/DelayedStereoChecks.cs) supplies
synthetic stereo textures with a stamp row and a separate chart scanline.
Each stamp identifies the eye, target generation, source frame and pose sample
time on one synthetic clock. The matcher reads only the stamps. It requires
both eyes to identify the same recorded sample within the selected frame
limit (zero through two) and a 25 ms age limit at submission. These limits
belong to this fixture. Reset discards history even when the new generation
reuses a frame number and timestamp.

The chart has a stationary point two metres away, 64 mm eye separation and
a 1000 pixel focal length. At 134 ms the latest recorded head position is
40 mm. The expected error in each eye is 0.5 pixels per millimetre of
translation since the texture's source pose. The check compares the latest
pose with the pose recovered from the stamp using the same eye composition
as the renderer.

| Delay in frames | Sample time | Head position | Age at submission | Latest pose error | Matched pose error |
| --- | --- | --- | --- | --- | --- |
| 0 | 131 ms | 40 mm | 3 ms | 0 px | 0 px |
| 1 | 121 ms | 30 mm | 13 ms | 5 px | 0 px |
| 2 | 109 ms | 12 mm | 25 ms | 14 px | 0 px |

The correction changes which pose describes the image. It leaves the image
and its age unchanged. A separate one-pixel marker displacement must remain
measurable after matching. No live texture stamping, compositor compensation
or sample-age inference from retained Unity frame labels is enabled.

### Moving target and replacement images

The same command checks a point moving horizontally at 2 mm/ms, at two
metres depth. Generation 9 starts at x = 0 and moves right. Generation 10
starts at −20 mm and moves left, with head positions of 20, 10 and 0 mm.
It reuses the three frame numbers and timestamps. Both eyes must align to
within 0.00000001 pixels using the sampled pose and scene time.

| Sample | Matched pose with target at 131 ms | Generation 9 pixels under a generation 10 stamp |
| --- | --- | --- |
| 109 ms | 22 px | 14 px |
| 121 ms | 10 px | 24 px |
| 131 ms | 0 px | 34 px |

These absolute errors apply to either eye. A retired stamp on either eye
blocks matching after reset. Replacing only a scanline leaves the current
stamp valid, so the separate geometry check must detect the error. This
synthetic test has known scene motion and cannot infer it from pose age.
