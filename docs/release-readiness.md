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

- **controlled-replay** records an exact replay with verified simulator-only
  inventory for the recorded stack.
- **invalidated** records historical observations that cannot be reused for
  this ZIP. Repacking identical files changes package.archiveSha256.
- **unverified** means no qualifying observation was supplied for the cell.
  An exact historical replay can still appear in its run list with
  simulatorOnlyQualified set to false. Pixel, pose and teardown observations
  retain their original scope.

Archive or replay verification failures return exit code 2 with no report.
A successful report may contain any combination of evidence states. Component
names are archive-relative and local input paths stay out of the report.
Standalone scripts and separate diagnostics do not contribute evidence. The
report is limited to controlled stack replay, with physical gameplay and broad
support outside its scope.

Run the focused checks with:

    python -m unittest discover -s tests -p test_release_readiness.py

## Simulator-only proof for stack runs

Retain steamvr-inventory.json during the authenticated run. Keep it with the
original launch.yaml, start.log, shutdown.json and actual private vrserver log.
The record has schema set to 1 and the following fields:

- run_id is the stack run directory name. profile is canted.
- session is the private openvr directory basename. server_pid is the positive
  integer vrserver PID recorded for that session.
- config, runtime, driver and server_log are the authenticated absolute paths.
- server_log_sha256 is the independently retained completed log SHA-256.
- client_run_id and player_pid are the controller session ID and integer
  player PID. launch_sha256 hashes the original launch.yaml bytes in lowercase.

The replay checks the startup and shutdown paths against the proof and requires
a unique connection for that player executable and PID in the pinned log
between headset activation and graceful exit. On Windows the reviewed
SteamVR inventory checker then verifies the complete log and sole
unityvrtest provider. Keep these private inputs local. The reports expose the
qualification flag and reason without the private paths.

Historical runs without contemporaneous proof remain eligible for historical
replay only. See the [driver isolation audit](driver-isolation-audit.md) for
the mixed-driver examples and their retained observations.

Future packaged stack runs capture this receipt automatically. The shared
inventory helper verifies private startup before the stack worker runs.
The worker rechecks admission before preparing deployment, before launch
and before each observation probe. After verified player restoration and
graceful SteamVR shutdown, the wrapper checks the completed log and publishes
the stack receipt only after the offline consumer accepts its player binding.
Before the stack worker is attempted, a partial startup or admission refusal
can use the same-shell [private boot capability](isolated-boot-check.md) for
shutdown without a probe. An accepted cleanup writes refusal-shutdown.json,
and the startup or admission error remains the run failure. If capability or
ownership checks fail, preserve the runtime for authorized recovery. After
the worker is attempted, ordinary owned shutdown still requires a fresh
inventory check before its idle probe. Preserve the private evidence if
shutdown or the final inventory check fails. This sequence requires separate authorization to launch SteamVR.
