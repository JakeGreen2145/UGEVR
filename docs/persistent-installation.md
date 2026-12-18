# Optional persistent installation

The default [session deployment](session-deployment.md) restores owned files after exit. A persistent install leaves loader and injector files in place between launches. Use a trusted extracted development distribution and a disposable, supported Mono game copy. The loader can execute when that copy starts outside the controller. No game is started by the installer.

Close the game and any launchers that might restart it. Keep one dedicated installation directory per game, outside the game and distribution directories. Keep that directory, including backups, until removal is verified. Use PowerShell 7 and the .NET 10 runtime.

Install and Update run the adjacent controller's [read-only player inspection](installed-player-inspection.md) for the injector payload or a target with a matching Unity data directory or GameAssembly.dll. Only a `mono_candidate` matching the selected executable hash can proceed. A refusal may leave the installation directory and lock file, but creates no generation and writes nothing into the game. File evidence cannot establish runtime support. Status, rollback, recovery and removal remain independent of this inspection and still enforce installation identity and receipt checks.

```powershell
$manager = './scripts/Manage-Installation.ps1'
$target = @{
    GameExecutable = 'X:\Games\Example\Example.exe'
    InstallDirectory = 'X:\UGEVR\Installs\Example'
}
& $manager @target -Operation Status
& $manager @target -Operation Install -DistributionRoot './payload'
& $manager @target -Operation Status
```

Only pass the extracted package's payload directory. The script treats its contents as the intended installation. Verify distribution hashes separately. Identical loader components are reused. A conflicting file blocks installation unless you explicitly supply its relative path through `-ReplaceRelativePath`. Review the conflicting bytes and any effect on other mods before selecting a replacement. An existing loader requires matching winhttp.dll, doorstop_config.ini and BepInEx/core/BepInEx.dll or explicit conflict resolution. Reuse is based on identical bytes and cannot establish runtime compatibility.

## Maintenance

Each line below is a separate choice. Review status before changing the installation.

```powershell
& $manager @target -Operation Update -DistributionRoot 'X:\Packages\Next\payload'
& $manager @target -Operation Rollback
& $manager @target -Operation Remove
& $manager @target -Operation Recover
```

- Update keeps a new generation and backs up replaced bytes. Only already-owned paths can be replaced without another conflict selection. An update that drops paths requires removal and a fresh install to avoid stale files.
- Rollback unwinds the most recent update. Remove unwinds all generations in reverse order. Reused files, unrelated files and frontend preferences remain outside installation ownership.
- Recover rolls back an interrupted install or update and resumes a pending rollback or removal. No recovery runs automatically. An unexpected target hash blocks normal mutation. During recovery a conflict preserves the changed file and the unresolved receipt. Review the original and current hashes before retrying. A changed executable requires identity review. Never edit the journal to bypass a refusal.
- The manager writes installation.yaml as a versioned YAML flow mapping. Each generation has a separate deployment-receipt.yaml and backups. Status reports the state, generation IDs and changed paths. Retired receipts and backups remain available locally for inspection. Treat them as private and protect the installation directory against modification.

Keep per-launch receipts separate. A transient restore refuses persistent generations. Do not run the manager concurrently with game launches, transient deployment, or a second manager using a different store. Its exclusive lock covers the selected installation directory. The process check is a snapshot. It cannot prevent an external launcher from starting a game later.

## Offline verification

Run `scripts/Test-PersistentInstallation.ps1`, `scripts/Test-InstallationRecovery.ps1` and `scripts/Test-SessionDeployment.ps1` from the source checkout. The recovery test interrupts a child process between target replacement and receipt completion.

After building the [console frontend](console-frontend.md), run `scripts/Test-InstallationProcess.ps1`. Two disposable copies of the console use the same executable name in different directories. The selected process blocks installation and removal while running. The other process remains alive. These synthetic checks do not establish loader initialization, physical gameplay or compatibility with another version.

## Interrupted deployment ownership

The journal records `preparing` before receipt creation. Only this state can recover a missing generation receipt by discarding an untouched generation. Before game files change, the installer writes the receipt and persists `deploying`. If that receipt goes missing, Recover preserves the journal and game files. Restore the matching receipt from backup before retrying. This also applies to older interrupted `deploying` journals whose mutation history cannot be established.
