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
| `build` | Source revision, dirty flag and archive and manifest fingerprints. These identifiers can reveal a private build. |
| `timing` | Window validity, Unity eye and tick-to-submit samples, SteamVR client intervals and total render GPU time from compositor history. These groups have independent sampling windows. Streaming data is unavailable. |

The sole input is the smoke runner's `report.json` (maximum 256 KiB). Missing
or invalid fields become YAML null. A missing, malformed or oversized report
fails collection. Invalid timing windows are diagnostic only. The summary
preserves reported outcomes without establishing physical usability, support
status or provenance. The approval binds exported bytes, so changes confined
to excluded data do not invalidate approval.

This first format excludes raw logs, paths, run identifiers, images, dumps,
saves and arbitrary attachments. It has no event timeline, reproduction steps,
effective configuration or attachment picker yet. Use a local disk outside
cloud-sync folders. The tool refuses linked run directories and reports but
cannot control external sync software or a concurrently modified checkout.

Run `python -m unittest discover -s tests -p test_support_bundle.py` for focused
offline coverage of inventory, approval, privacy and failure handling.
