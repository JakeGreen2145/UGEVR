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

## Version 1

Only unmodified controller exports are supported. The ZIP is limited to 128 KiB and contains exactly two stored entries in this order.

1. `manifest.yaml` (4 KiB maximum) uses the controller's flat UTF-8 YAML mapping. In order, it carries `schema_version` ("1"), `profile_id` (canonical nonzero lowercase GUID), `game_id`, `build_sha256`, `package_schema_version` ("1"), `component` ("config.txt"), `config_sha256` (lowercase SHA-256 of the second entry) and `dependencies` ("none").
2. `config.txt` (64 KiB maximum) contains the serialized shared layer with its revision and supported Tracking and Rendering settings. Authored shared world scale and camera presets travel with the profile. Review those values before sharing.

Import reads bounded entries in memory, validates identity and typed settings, then compares the entire ZIP with the canonical controller encoding. This includes timestamps, attributes, entry names, headers and trailing data. Repacking or editing the ZIP can cause rejection. Edit the source profile and export again. No archive path is extracted. Extra or duplicate entries, subdirectories, links, traversal, nested archives, scripts, binaries, unknown fields, unsupported versions and dependencies are refused.

Export rebuilds both files from validated fields. It omits free-form comments, global and session values, personal overrides and calibration, local paths, secrets, evidence, activation records, game assemblies, interop caches and every other file. It stages beside the requested ZIP and refuses to overwrite an existing destination.

## Replacement and recovery

Import validates the package before creating store files. It takes an exclusive per-game shared writer lease. A first install stages the two shared files in a sibling directory and publishes them by rename. An update requires matching installed profile ID, game and build and a readable valid prior layer. It atomically replaces only `shared/config.txt`. Other files and local activation decisions stay untouched. A failed publication keeps the prior selection usable. A lock file can remain after release.

A successful import can replace a newer revision with an older one. Export the current shared settings to a separate ZIP first if you want to restore them later. There is no automatic backup, power-loss guarantee, hostile filesystem race protection or migration from other formats. This slice excludes UEVR conversion, executable packaging, activation and live application.

Run `python tests/test_profile_packages.py` after building. The tests use temporary stores and the public CLI. The replacement failure check uses Windows file sharing.
