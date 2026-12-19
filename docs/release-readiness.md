# Offline development ZIP readiness report

Run from the repository with Python 3.11 or newer and the
[simulator Python dependencies](simulator-feedback.md). Get the expected ZIP
SHA-256 from a trusted build record. The report verifies the ZIP against that
pin, checks its file membership and component checksums against distribution.yaml,
and writes JSON to stdout. It hashes and parses a private temporary copy without extracting archive members.

    python -m diagnostics.release_readiness candidate.zip --sha256 <trusted-sha256>

Supply trusted retained stack evidence with each run's original extracted
distribution. Keep its original sibling ZIP where the recorded identity
includes an archive hash. Repeat --stack for additional observations.

    python -m diagnostics.release_readiness candidate.zip --sha256 <trusted-sha256> --stack <run-dir> <original-package-dir>

The report uses the [24-cell compatibility inventory](compatibility-matrix.md).
Every supplied run must pass the existing replay. A replay matches only the
exact ZIP identity for its recorded player, cell and options. Each cell shows
its evidence state, reason and any run-level changed fields.

- **controlled-replay** records a matching observation for the recorded stack.
- **invalidated** records historical observations that cannot be reused for
  this ZIP. Repacking identical files changes package.archiveSha256.
- **unverified** means no qualifying observation was supplied for the cell.

Archive or replay verification failures return exit code 2 with no report.
A successful report may contain any combination of evidence states. Component
names are archive-relative and local input paths stay out of the report.
Standalone scripts and separate diagnostics do not contribute evidence. The
report is limited to controlled stack replay, with physical gameplay and broad
support outside its scope.

Run the focused checks with:

    python -m unittest discover -s tests -p test_release_readiness.py
