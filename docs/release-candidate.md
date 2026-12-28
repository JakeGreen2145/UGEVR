# Game-free release candidate

Build and verify a private release candidate from the committed Windows x64
[contributor inputs](contributor-build.md). Use Windows PowerShell 5.1 for
the contributor scripts, Python 3.11 or later with the
[simulator Python dependencies](simulator-feedback.md) for packaging, and
PowerShell 7 with .NET 10 for the detached deployment check. No game
installation is required.

## Build and package

In the following commands, supply the installed editor and official pinned
BepInEx archive as documented for the contributor build. Use a fresh private
directory root. Optional offline Lua examples follow the contributor build
opt-in and stay outside the payload. Add -IncludeFrontend to the contributor
build to include the console in the candidate. The default still produces the
controller-only layout.

    $work = Join-Path $env:TEMP ("ugevr-rc-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $work
    .\scripts\Build-Contributor.ps1 @inputs -Destination "$work\build"
    $export = .\scripts\Contributor-Artifacts.ps1 -BuildDirectory "$work\build" -Destination "$work\artifacts"
    $candidate = python -m diagnostics.release_candidate pack --artifacts "$work\artifacts" --contributor-sha256 $export.PublicManifestSha256 --bepinex $inputs.BepInExArchive --version 0.1.0-rc.1 --destination "$work\candidate" | ConvertFrom-Json
    $zip = Join-Path "$work\candidate" $candidate.archive

Keep the returned archive SHA-256 as a trusted pin. The producer pairs the
public export and its exact private symbol manifest before packaging. It takes
the deployment scripts, loader configuration and OpenVR files from the
contributor commit. It verifies the official BepInEx archive and loader
configuration pins. The versioned ZIP includes the development payload layout,
a framework-dependent controller, a transient deployment script, pose examples
and a manifest with component hashes, source revision, tool and dependency
identities, and omissions. It has no PDBs, original private provenance, game
or Unity files, SDK apphosts, persistent installation tools, or runtime
evidence. Candidate files are screened for private paths. The pinned, unmodified
BepInEx and OpenVR binaries may still contain their upstream build paths. Keep the separate private-symbols directory and the build workspace
private. The packaged [notices](../THIRD_PARTY_NOTICES.md) include the [MIT license](../LICENSE) for UGEVR and describe separate dependency terms.

## Verify and consume

Verify the exact pinned ZIP and its matching symbols into a new destination.

    python -m diagnostics.release_candidate verify --archive $zip --sha256 $candidate.archiveSha256 --symbols "$work\candidate\private-symbols" --extract-to "$work\extracted"
    dotnet "$work\extracted\controller\UGEVR.Controller.dll" --help

For an opt-in console build, run the frontend DLL beside the paired controller
and their runtime metadata. A preferences read uses built-in defaults until a
preference is explicitly saved. To read a disposable console home, set
UGEVR_FRONTEND_HOME to an absolute temporary path first.

    dotnet "$work\extracted\controller\UGEVR.Frontend.dll" preferences show

The verifier checks archive membership, component hashes and the exact private
symbol association before writing extracted files. The JSON result lists
verified archive-relative component SHA-256s, the checked omissions, and
symbol coverage for DLL, EXE and OBJ files. A `verified-private` entry shows
the matching PDB name and SHA-256 from the paired private manifest. An
`unavailable` entry has no verified matching symbol in that manifest.
Pairing is based on the original build provenance and does not check PDB
debugger IDs. The report contains no private directory paths.
An interrupted operation
can leave private partial output. Retry in a fresh destination. For the
existing archive and controlled-evidence report, use
[release readiness](release-readiness.md) with the same ZIP pin.

To check the detached controller and deployment files, run the synthetic
fixture test below. It generates data-only PE and managed metadata, performs
read-only controller inspection, checks conflict refusal, explicitly deploys
to the temporary fixture with the extracted script, then compares the complete
relative inventory and hashes after rollback. For a console candidate the same
check also opens read-only frontend inspection, reads preferences from an
isolated home, previews a profile change and cancels before writing. The
fixture is never launched.

    python tests/check_release_candidate.py --archive $zip --sha256 $candidate.archiveSha256 --symbols "$work\candidate\private-symbols"

The focused producer and verifier tests run with
`python -m unittest discover -s tests -p test_release_candidate.py`.
Candidate verification establishes offline packaging and fixture behavior.
The development distribution remains the S1 packaging and runtime route.
