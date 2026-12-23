# Shared profile ZIPs

The desktop controller can transfer an authored [shared profile](profiles.md#file-formats-and-identity) between stores. The source needs both `shared/profile.yaml` with a declared build hash and `shared/config.txt`. Personal saves alone do not create a shareable profile.

Build with `dotnet build controller/UGEVR.Controller -c Release`. In PowerShell 7, substitute your game ID, actual executable SHA-256 in lowercase and store paths. Choose a new ZIP filename in an existing directory.

```powershell
$identity = @('--game-id', 'steam:383870', '--build-sha256', 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa')
scripts/UGEVR.ps1 profile export @identity --storage-root C:\VR\author --archive C:\VR\shared.zip
scripts/UGEVR.ps1 profile import @identity --storage-root C:\VR\player --archive C:\VR\shared.zip
scripts/UGEVR.ps1 profile resolve @identity --storage-root C:\VR\player
```

The example hash is illustrative. Both commands compare the supplied fingerprint with the profile constraint. Neither reads the game executable nor proves compatibility. Check the returned `shared_profile` and `config_sha256`. A digest detects inconsistency and does not authenticate a publisher. Import changes saved settings only. Resolution shows whether personal settings still take precedence.

## Review before import

Use the [console frontend](console-frontend.md#review-a-shared-package) for interactive confirmation. For automation, run `profile inspect-package` with the same arguments as import. It validates the archive and destination without creating store files. Review `change` (install, replace or unchanged), the shared profile ID and the current and incoming values. An unset incoming value removes that shared setting. A formatting or comment change can replace a file even when its setting values match.

Pass the returned `plan_sha256` to `profile import` as `--expected-plan HASH`. The controller rechecks the destination path, profile identity, incoming settings and exact previous configuration under the import lock before publication. A mismatch requires a fresh review. Existing scripts that omit this option still import directly. The comparison covers the shared layer. Personal overrides remain effective and no running game is updated.

## Keep selected shared overrides

When replacing a shared profile, pass `--keep-shared Tracking.UnitsPerMeter,Tracking.CameraPreset1` to `UGEVR.Frontend import-profile` to keep those installed settings. Use canonical setting names separated by commas. Each name must identify a value in the installed shared layer that differs from the package value or would be removed by the package. The review shows the current, package and resulting values. All other settings follow the package, including removal of unlisted settings absent from the package. Confirm only after reviewing the result.

For automation, pass the same `--keep-shared` list to `profile inspect-package` and `profile import`. The import requires the reviewed `--expected-plan`. The plan binds the original package, exact previous configuration, destination, resolved settings and keep list. The response's `archive_config_sha256` identifies the original package config, and `config_sha256` identifies the resulting shared config. If the final values match the installed layer, the controller preserves the exact installed bytes and creates no rollback receipt. Otherwise it serializes the mixed layer at the next installed revision and creates the normal rollback receipt for the previous bytes.

The original typed profiles already used v1 metadata and INI-style settings, and the initial ZIP implementation already used the current v1 archive layout. Those earlier settings remain readable. An authored profile without a build fingerprint can still resolve as unverified and requires a declared matching fingerprint before entering the package workflow. [Initial profile format](https://github.com/JakeGreen2145/UGEVR/blob/5840387f9b1bfa54fe30e3442591133192c13d69/docs/profiles.md#file-formats-and-identity) · [Initial package codec](https://github.com/JakeGreen2145/UGEVR/blob/2baf3087b40ade2aa763fd4d55f2a2717114c285/controller/UGEVR.Controller/ProfilePackages.cs)

## Version 1

The controller exports a canonical ZIP, including for [UEVR settings conversions](uevr-profile-conversion.md). The ZIP is limited to 128 KiB and the canonical export contains exactly two stored entries in this order.

1. `manifest.yaml` (4 KiB maximum) uses the controller's flat UTF-8 YAML mapping. In order, it carries `schema_version` ("1"), `profile_id` (canonical nonzero lowercase GUID), `game_id`, `build_sha256`, `package_schema_version` ("1"), `component` ("config.txt"), `config_sha256` (lowercase SHA-256 of the second entry) and `dependencies` ("none").
2. `config.txt` (64 KiB maximum) contains the serialized shared layer with its revision and supported Tracking and Rendering settings. Authored shared world scale and camera presets travel with the profile. Review those values before sharing.

Settings-only import also accepts the same canonical manifest and config bytes
repacked flat or under one root folder, with an optional empty directory
record for that root. A root has 1–64 ASCII letters, digits, spaces,
underscores or hyphens and begins and ends with a letter or digit. Reserved
Windows device names are refused. Repacked entries may be stored or deflated
and may appear in either order. Review reports `archive_layout` and
`package_sha256`. Importing a repack requires the inspected
`--expected-plan`, which binds the exact repacked bytes as well as the
canonical profile identity and destination state. Export remains flat and
canonical.

Import reads bounded entries in memory and validates identity and typed
settings. Repacked ZIPs need matching local and central names, lengths,
checksums and other entry headers, with no gaps, prefixes or trailers.
Deflated entries must end at the declared compressed boundary.
Archive comments, extra fields, encryption, split archives, ZIP64 and
streamed data-descriptor headers are outside the supported repack format.
No archive path is extracted. Extra or duplicate entries, deeper folders,
mixed roots, links, traversal, nested archives, scripts, binaries, unknown
fields, unsupported versions and dependencies are refused. Edit the source
profile and export again to change the settings. Component ZIPs still
require the exact canonical v2 encoding.

Export rebuilds both files from validated fields. It omits free-form comments, global and session values, personal overrides and calibration, local paths, secrets, evidence, activation records, game assemblies, interop caches and every other file. It stages beside the requested ZIP and refuses to overwrite an existing destination.

## Replacement and recovery

Import validates the package before creating store files. It takes an exclusive per-game shared writer lease. A first install stages the two shared files in a sibling directory and publishes them by rename. An update requires matching installed profile ID, game and build and a readable valid prior layer. It atomically replaces only `shared/config.txt`. Other files and local activation decisions stay untouched. A failed publication keeps the prior selection usable. A lock file can remain after release.

A successful import can replace a newer revision with an older one. When the bytes change, import first saves the exact previous shared config in the game's local `rollback/<rollback_id>.txt` and returns `rollback_id` on success. Keep that receipt. First installs and identical imports have no previous change to undo and return no ID. Backups may contain private comments. They stay outside the ZIP and remain until you delete them.

To undo a replacement, use the same game, build and store. No archive is required.

```powershell
$rollbackId = Read-Host 'Paste the rollback_id from import'
scripts/UGEVR.ps1 profile rollback @identity --storage-root C:\VR\player --rollback-id $rollbackId
scripts/UGEVR.ps1 profile resolve @identity --storage-root C:\VR\player
```

Rollback takes the same writer lease and validates the backup as shared settings. The ID binds the game, profile ID, build and SHA-256 hashes of both file snapshots. Missing or damaged backups and later shared edits (even comments) cause refusal. Undo successive replacements in reverse order. The check compares content, so returning to identical bytes makes the corresponding ID usable again. Rollback atomically restores only the shared config, including revision, formatting and comments. Its `config_sha256` covers the restored bytes. Personal calibration and overrides still take precedence.

If import stops before the final rename, the old settings remain active. Run `profile resolve` and retry the import. A retry can reuse an intact backup. An interrupted command can leave ignored temporary files or a backup without a receipt. If the rename completed before receipt delivery, the replacement is already installed. The backup filename supplies the ID. Verify the intended backup before using it. These checks assume a trusted local store and provide no power-loss or hostile filesystem race guarantees.

Run `python tests/test_profile_packages.py` after building. The tests use temporary stores and the public CLI. On Windows they also block publication, kill a staged import, resolve the previous settings, retry and roll back.

## Version 2 executable disclosure

The default export remains a v1 settings ZIP. To deliberately include executable components, add one or more of `--native-component PATH.dll`, `--managed-component PATH.dll`, and `--lua-component PATH.lua` to `profile export`. The ZIP adds only the explicitly supplied files. The author declares each component kind, and the controller treats the contents as opaque bytes. Paths or extension types do not verify publisher identity or code compatibility.

V2 keeps the v1 identity and canonical settings format. Its manifest sets `package_schema_version` to `2` and adds a lowercase SHA-256 for each declared kind using `native_sha256`, `managed_sha256` or `lua_sha256`. The corresponding stored entries appear after `manifest.yaml` and `config.txt` in native, managed, Lua order when present. Their exact paths are `components/native.dll`, `components/managed.dll` and `components/script.lua`. Each is nonempty and at most 1 MiB. The archive is limited to 4 MiB. Missing, duplicate, unlisted and altered entries, unexpected paths and ZIP metadata outside the canonical encoding cause refusal. The controller never extracts paths or opens nested archives.

`profile inspect-package` shows component paths, declared kinds, byte counts and exact SHA-256 digests alongside the settings changes. V2 import requires the resulting `--expected-plan`, which also binds the exact ZIP bytes. The [console import and component review](console-frontend.md#review-and-select-package-components) display the same inventory. Import writes only the settings and existing rollback data. Executable bytes remain in the supplied ZIP, and import leaves local selection records and personal settings untouched.

### Select or revoke exact component versions

Use the same game, build, store and absolute ZIP path for review and selection.

```powershell
$package = @('--game-id', 'steam:383870', '--storage-root', 'C:\VR\player', '--archive', 'C:\VR\components.zip')
scripts/UGEVR.ps1 profile inspect-components @package --build-sha256 $build
$luaPlan = Read-Host 'Paste lua_plan_sha256 after reviewing the exact package and component'
scripts/UGEVR.ps1 profile select-component @package --build-sha256 $build --component lua --expected-plan $luaPlan
scripts/UGEVR.ps1 profile revoke-component @package --component lua
```

Selection records are private to the store and scoped to the game, normalized archive path and component kind. Each selection binds the exact ZIP bytes, exact component bytes, profile ID, build and revocation generation. BOM and line endings are part of the digest. Review reports `selected` for a matching record and `stale` for an existing record that differs from the reviewed bytes or scope. A missing or revoked selection reports `unselected`. Revoked components also carry `<kind>_selection_reason: "revoked"`, which the console displays separately. Changing any bytes in the ZIP requires a new selection for that version. Choosing a different path or kind requires its own review. Restoring the exact selected bytes can match the same selection if it was neither superseded nor revoked.

Revocation works even when the archive is missing. It invalidates earlier review tokens for the same path and kind and requires a fresh review to select again. These commands record an offline user choice. They report `execution_authorized: "false"` and establish no publisher trust. A controlled host needs the separate one-use request below.

Run `python tests/test_profile_components.py` after building the release console frontend to verify disclosure, exact-byte binding, revocation and settings-only import.

### Issue one request to a controlled Lua host

Use this workflow only for a locally trusted Lua source and an explicitly approved controlled host. Start that host through its own documented procedure and take the opaque SHA-256 host ID it prints. The host derives a fresh ID from its managed assembly digest and a random nonce, and is responsible for independently approving the exact script digest. The controller treats the ID as an attempt binding within a trusted local store.

```powershell
$luaRequest = @('--storage-root', 'C:\VR\player', '--archive', 'C:\VR\components.zip',
                '--game-id', 'steam:383870', '--build-sha256', $build,
                '--profile-id', $profileId, '--host-id', $hostId)
scripts/UGEVR.ps1 profile inspect-lua-request @luaRequest
$approval = Read-Host 'Paste plan_sha256 after checking the host, package and Lua digests'
scripts/UGEVR.ps1 profile issue-lua-request @luaRequest --expected-plan $approval
```

Give the resulting `request_id` to that controlled host through its manual approval prompt. Inspection does not create a request. Issuing another request replaces the outstanding request for the same host ID in the same game store. Import and selection alone create no request. Use a fresh host ID and a fresh request for each host-approved attempt, including reloads.

The managed `LuaPackageHandoff.Consume` API spends a matching request before revalidating the normalized archive path, store, game, build, profile, current selection revision, revocation state and exact ZIP and Lua SHA-256 digests. A failed revalidation or callback spends that request. The API passes at most 16 KiB of raw Lua bytes and the lowercase digest directly to the synchronous caller while holding the package lease. The callback must not reenter package commands. The controlled host performs its own trust check before using those bytes. This handoff never extracts a file, starts a host or admits native or managed components.

For ongoing use, `LuaPackageHandoff.ConsumeTracked` returns a receipt after the
same synchronous callback succeeds. On the consuming thread, call
`receipt.RunIfCurrent(action)` before each protected operation. This takes the
store lease, revalidates the original plan including the selection revision,
then runs the action synchronously under that lease. An exception during
validation or delivery permanently retires the receipt. Dispose it on stop.
Keep disk access outside render callbacks. The receipt cannot stop a client
by itself. The [controlled Lua host](../tests/LuaHandoff/Handoff.md) owns
detachment and requires fresh manual approval after retirement.

Build the offline receiver with `dotnet build tests/ProfileLuaHandoff -c Release` and run `python tests/test_profile_lua_handoff.py`. The receiver verifies the bytes and lease without loading Lua.

## Portable adaptation scope

The settings package carries every authored shared field listed by
`profile resolve` with a setting type. This includes render scale, near clip
limit, spectator mode, desktop scene suppression, pose completion timing, base motion smoothing, world
scale, game tilt, the active camera slot and all three camera offsets. These
fields retain their saved values and revision through settings export and
import. A fresh settings-only export of the imported layer produces the same
canonical ZIP.

Build-specific UI layouts, console display preferences, controller binding
maps and scene attachments use separate contracts outside the shared settings
ZIP. The export receipt lists omitted data, including private layers,
calibration, activation and unselected files. An archive can carry explicitly
declared native, managed and Lua bytes in v2. Import discloses those bytes
and installs the shared settings. Component selection and script-specific
runtime or saved state stay outside the package transaction.

The package test suite exercises all typed settings together, both ZIP
versions, exact selected component bytes and the excluded private data using
two disposable stores. It does not run a game or load a component.

The same suite checks nested and disguised executable paths through package
and component inspection, import and selection. Only the declared canonical
component paths can reach disclosure. Their extensions identify the declared
kind and confer no trust. Refused archives leave the prior shared settings,
personal settings and component selection records byte-for-byte intact.


## Alternate shared settings

An existing build-bound default shared profile can have saved settings-only
alternates for the same game and executable fingerprint. Use the same
`--game-id`, `--build-sha256`, and `--storage-root` throughout.

1. Run `profile inspect-alternate --archive PATH` and review the package identity
   and settings. Run `profile store-alternate --archive PATH --expected-plan SHA`
   with the returned `plan_sha256` to save it.
2. Run `profile inspect-shared-selection --profile-id ID` to review a saved
   alternate. Confirm with `profile select-shared --profile-id ID --expected-plan SHA`.
   Use `default` as the ID in both commands to return to the original profile.

The controller remembers the selection per game. Normal resolution layers
personal and session overrides over it. To use the newly selected profile in a
running game, launch again. Ordinary shared import, export, and rollback still
operate on the default package. Saved alternates accept settings-only packages
and never participate in component selection or consent.
