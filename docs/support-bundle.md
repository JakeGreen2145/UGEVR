# Review a smoke support bundle

This local diagnostic implements part of [#40](https://github.com/JakeGreen2145/UGEVR/issues/40).
Use Python 3.12 with PyYAML in a trusted local checkout. Pick a completed smoke run
under `evidence/`. Supply its directory name, with no path components. Run from
the repository root. The first command previews all selected fields without writing.

```powershell
$run = 'smoke-d533ab33c99f4628890c7364026ee587'
python diagnostics/support_bundle.py $run --select outcome build timing
```

Inspect the YAML contents, privacy disclosures, omitted sections and inventory.
Remove unwanted section names and repeat the preview. After review, substitute
the top-level SHA-256 for the placeholder and use the same selection.

```powershell
$approved = '<reviewed SHA-256>'
python diagnostics/support_bundle.py $run --select outcome build timing --approve $approved
Get-FileHash -LiteralPath "evidence/support-$approved.zip" -Algorithm SHA256
```

The exporter rebuilds the archive in memory and refuses changed bytes or an
existing output. It writes only to the local evidence directory and has no
upload step. Check that the resulting file hash matches before sharing manually.
A failed write can leave a partial file. Discard an incomplete file after checking
its path and hash. The ZIP contains a versioned YAML manifest with member sizes
and SHA-256 hashes plus one YAML document per selected section.

| Section | Included fields and limits |
| --- | --- |
| `outcome` | Game name, reported scenario and worker verdicts, restoration, runtime stop, staged copy removal and categories of reported failures. Error messages are excluded. |
| `build` | Source revision, dirty flag, archive and manifest fingerprints, and session-bound deployed component hashes when present. These identifiers can reveal a private build. |
| `configuration` | Last injector heartbeat's tracking scale and tilt, render scale, camera slot and offset in millimeters, and acknowledged and tracking revisions. These can reveal personal calibration. Both live tracking fields must be present together with an acknowledged tracking revision. This is one snapshot, not a history of the settings used at every checkpoint. |
| `timing` | Window validity, Unity eye and tick-to-submit samples, SteamVR client intervals and total render GPU time from compositor history. These groups have independent sampling windows. Streaming data is unavailable. |
| `timeline` | Last 128 transitions at most, event sequence, relative stopwatch ticks and frequency, generation, frame, submitted pairs, revision, drop count and write failures. Input/session states and exception categories are allowlisted. Camera identifiers and absolute timestamps are omitted. |

The build summary includes the selected player executable, deployed injector
and deployed render bridge SHA-256 values when the worker verified the
deployment files and the retained receipt matches the run, PID, process
start time and executable hash. It includes the receipt's Unity version when
that field has a recognized format. When the original distribution manifest is retained, the exporter checks its
digest and matches the injector and bridge entries. If the manifest is absent,
the summary labels those deployment hashes as worker-reported. This evidence
does not establish loaded-module identity or the runtime version. Older reports and
failures before deployment verification show this group as unavailable.

To review just the transition history, run
`python diagnostics/support_bundle.py $run --select timeline`. This selection
also reads the session's `receipt.yaml` and `injector-status.yaml` (256 KiB each
maximum) and `injector-timeline.yaml` (64 KiB maximum). The executable must match
the scenario. The receipt, status and snapshot must agree on run and process,
and retained sequences and loss counters must agree with the published status.
A missing or inconsistent selected timeline stops export. A nonzero drop count
means earlier events are missing. A zero count cannot establish continuous
tracking or the absence of errors between transitions.

Select [`retained-timeline`](retained-timeline-support.md) to review a separate
summary with frame and pose-capture associations and independent timing sources.

## Diagnose rendering from the ZIP

If you have only the approved ZIP, open `render-evidence.yaml` as text. This
section contains all the comparisons below. No session files or game install
are needed to read it. If the section is absent, the older timing summary and
submitted pair counters cannot establish projection or pixel agreement.

To include the section at collection time, install the simulator Python
dependencies (NumPy and Pillow in addition to PyYAML). Use the same preview
and approval procedure.

```powershell
python diagnostics/support_bundle.py $run --select render-evidence
python diagnostics/support_bundle.py $run --select render-evidence --approve '<reviewed SHA-256>'
```

Read each observation independently. For example, an over-budget GPU P95,
a right-eye projection difference and a left-eye pixel difference can coexist.
The report does not attribute one to another.

| Field | Interpretation |
| --- | --- |
| `timing` | Compare four positive P95 values against the recorded budget only with a valid window, positive eye and history counts and zero skipped slots. Check `overBudget` for the series involved. Missing samples, invalid windows, skipped slots and a contradictory reported verdict are distinct from an overrun. The windows have no per-capture time join. |
| `captureState` | Only session-correlated capture metadata supplies rows. Missing inputs, legacy capture records or a withheld series leave timing independently readable. Inconsistent session identity or timeline audit fails collection. `poseFieldsPresent` indicates numeric position and rotation availability only. |
| Each eye's `projection` | Maximum absolute differences compare the pre-callback matrix rows X, Y and W with the perspective matrix from the captured OpenVR tangents. A difference above 0.00002 can include deliberate jitter. Depth and later camera changes are outside this comparison. Missing or wrong-frame diagnostics cannot produce a match. |
| Each eye's `submission` | Compare the eye PNG with the vertically flipped submitted BMP by RGB pixel. Inspect `differentPixels` and `comparedPixels`, or a size mismatch. Missing or unreadable files leave the comparison unavailable. A match says nothing about compositor acceptance or the displayed image. |

The smoke producer withholds eye and tick-to-submit P95s for zero-duration
totals and rejects compositor history with zero GPU or client intervals.
An explicit zero P95 in an otherwise complete, reportedly valid window is
`invalid-p95`. The report preserves the zero and any other series above budget.
A missing P95 instead leaves the comparison unavailable.

The collector checks at most 128 captures. Image association uses capture
filenames. It reads only the session's local images, skips redirected bitmap
storage, and limits each image to 64 MiB encoded and 16,777,216 pixels.
Camera diagnostic JSON is limited to 256 KiB per frame. No image, matrix,
camera name or pose vector is included. Approval binds the exported observations,
so different source pixels with unchanged summary counts can have the same digest.

## Format and limits

The v1 format is unchanged. A receipt can still quote its decimal process ID.
The status and snapshot must use integer process IDs and timeline counters,
including sequence numbers. Boolean and floating-point substitutes are rejected.
The written count must equal the total, with exactly `max(0, total - 128)`
drops. A successful retry can therefore report earlier write failures. If a
timeline is unavailable, you can still review and approve other sections by
omitting `timeline` from the selection.

All selections read the smoke runner's `report.json` (maximum 256 KiB). Missing
or invalid fields become YAML null. A missing, malformed or oversized report
fails collection. Invalid timing windows are diagnostic only. The summary
preserves reported outcomes without establishing physical usability, support
status or provenance. The approval binds exported bytes, so changes confined
to excluded data do not invalidate approval.

This first format excludes raw logs, paths, run identifiers, images, dumps,
saves and arbitrary attachments. It has no reproduction steps
or attachment picker yet. Use a local disk outside
cloud-sync folders. The tool refuses linked run directories and reports but
cannot control external sync software or a concurrently modified checkout.

Timeline review also uses the smoke audit dependencies (NumPy and Pillow).
Run `python -m unittest discover -s tests -p test_support_bundle.py` for focused
offline coverage of inventory, approval, privacy and failure handling.
On Windows with the .NET Framework 4 C# compiler, the flood test compiles
`src/SessionTimeline.cs` in a temporary directory, forces one failed flush,
then checks the recovered snapshot through preview and approved ZIP export.
It uses a fixture receipt and a status document built from the writer's counters.
The test skips when the compiler is absent. It measures neither player overhead
nor live session behavior.
