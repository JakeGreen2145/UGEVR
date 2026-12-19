# Shared settings ZIPs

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

## Version 1

Only unchanged ZIPs produced by the controller are supported, including [UEVR settings conversions](uevr-profile-conversion.md). The ZIP is limited to 128 KiB and contains exactly two stored entries in this order.

1. `manifest.yaml` (4 KiB maximum) uses the controller's flat UTF-8 YAML mapping. In order, it carries `schema_version` ("1"), `profile_id` (canonical nonzero lowercase GUID), `game_id`, `build_sha256`, `package_schema_version` ("1"), `component` ("config.txt"), `config_sha256` (lowercase SHA-256 of the second entry) and `dependencies` ("none").
2. `config.txt` (64 KiB maximum) contains the serialized shared layer with its revision and supported Tracking and Rendering settings. Authored shared world scale and camera presets travel with the profile. Review those values before sharing.

Import reads bounded entries in memory, validates identity and typed settings, then compares the entire ZIP with the canonical controller encoding. This includes timestamps, attributes, entry names, headers and trailing data. Repacking or editing the ZIP can cause rejection. Edit the source profile and export again. No archive path is extracted. Extra or duplicate entries, subdirectories, links, traversal, nested archives, scripts, binaries, unknown fields, unsupported versions and dependencies are refused.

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
