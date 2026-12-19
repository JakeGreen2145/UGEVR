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
