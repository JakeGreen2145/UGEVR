# Explicit native pose extension

Run `powershell -NoProfile -ExecutionPolicy Bypass -File sdk\examples\native-extension\Test.ps1`
in an x64 VS 2019 Native Tools prompt. The test builds a C DLL with the
public pose header, pins its SHA-256 in a separate host and uses a fresh
directory under `build/NativeExtension`. Keep this private directory trusted.
The digest binds the local build. It does not establish third-party trust.

Only `--approved-fixture` enables the fixed adjacent DLL. The host rejects
missing or mismatched files before loading and restricts dependency lookup
to System32. It queries the one fixture export first with an incompatible
version, verifies removal, then subscribes through the resident pose v1
publisher. The host owns the receipt and all callback work is synchronous.

During the second pose-ready callback the extension requests unload. The
owner seals delivery, observes busy and lets that callback finish its read.
After return, successful stop clears the publisher's client. Only then does
the owner release its module reference and verify the DLL is absent and
later publication stays stopped. This exception to the usual resident-code
rule depends on this specific extension having no other registrations,
threads, queued work or retained pointers. No general plugin loading, game
integration or VR runtime is involved.
