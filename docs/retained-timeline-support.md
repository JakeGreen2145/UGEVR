# Review a retained timeline for a local support bundle

Use the existing [support bundle workflow](support-bundle.md) to review the
`retained-timeline` section for a completed simulator smoke run.

```powershell
python diagnostics/support_bundle.py $run --select retained-timeline
python diagnostics/support_bundle.py $run --select retained-timeline --approve '<reviewed SHA-256>'
```

The first command writes only the preview to stdout. To cancel, omit the second
command. The approval rebuilds the selected ZIP and checks the exact SHA-256
before creating a fresh local file. Changes that affect the selected projection
require a new preview. The exporter uses local inputs and has no upload step.
The existing `timeline` section still provides the original event transitions,
and existing selections retain their prior export format and hashes.

The section validates the retained event ring against the same run and process
in the smoke receipt and injector status. It includes relative stopwatch ticks
and frequency, generation, frame, sequence, command revision, submitted pairs,
ring overwrites and failed writes. It also discloses reported package
fingerprints and the recorded adapter module ID. The adapter ID and timing data
can identify a private build or hardware configuration.

The capture projection uses the [retained viewer's validation](retained-timeline.md).
A correlated capture must match the receipt and timeline run, process, runtime,
adapter module, capability and stopwatch identity. It exports frame and
revision associations and flags for sparse, missing or earlier pose
observations. Legacy captures supply frame labels with an unavailable stopwatch
join. The export excludes pose vectors, screenshots, HTML, raw logs, paths,
absolute timestamps, run/process identifiers, camera names and free-form text.

| Source | Interpretation |
| --- | --- |
| CPU wall | Generation/frame and intervals from retained stdout. Values may include scheduling, submission or acknowledgement waits. |
| Eye GPU | Generation/frame and per-eye intervals from retained stdout. |
| Compositor | Timing probes with a matched focus and renderer PID. Indices belong to the compositor. Invalid, repeated and zero timing are flagged, and reported drops remain per probe. |
| Streaming | Unavailable in this evidence route. |

Stdout associations are recorded labels without a separate process or clock
join. No timing source is aligned to the event stopwatch. Cross-source clock
uncertainty is unavailable. Empty and invalid sources are explicit, and gaps in
the event ring or pose captures cannot establish frame drops. The summary
includes at most 128 ring events, 128 pose capture associations and 64 rows
per timing source. Timing row counts expose omissions, and the stdout
collection cap is flagged separately. Input limits are 64 KiB for the timeline,
8 MiB for stdout and 256 KiB per receipt, capture or probe. An inconsistent
selected event ring prevents export. Reselect other sections if its inputs
are unavailable.

Run the offline fixture, including preview cancellation, changed-input refusal,
exact export inventory and network call guards, with:

```powershell
python -m unittest discover -s tests -p test_retained_support.py
```
