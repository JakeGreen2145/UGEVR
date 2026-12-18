#requires -Version 7.0
param([string]$FrontendPath = "$PSScriptRoot/../frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe")
$ErrorActionPreference = 'Stop'
$frontend = (Resolve-Path -LiteralPath $FrontendPath).Path
$folder = Join-Path ([IO.Path]::GetTempPath()) ("UGEVR preferences " + [guid]::NewGuid().ToString('N'))
$previousHome = $env:UGEVR_FRONTEND_HOME
$file = Join-Path $folder 'preferences.yaml'
function Assert-Frontend([string[]]$Arguments, [int]$ExitCode, [string[]]$Expected) {
    $out = '' | & $frontend @Arguments 2>&1 | Out-String
    if ($LASTEXITCODE -ne $ExitCode) { throw "Unexpected exit code $LASTEXITCODE in $out" }
    foreach ($item in $Expected) {
        if (!$out.Contains($item)) { throw "Missing '$item' in $out" }
    }
}
try {
    $env:UGEVR_FRONTEND_HOME = $folder
    Assert-Frontend @('preferences','show') 0 @('built-in defaults', 'compact', 'short')
    Assert-Frontend @('preferences','reset') 0 @('built-in defaults')
    Assert-Frontend @('preferences','save','other','short') 2 @('Preferences unavailable')
    Assert-Frontend @('inspect',$frontend) 0 @('Engine        unconfirmed')
    if (Test-Path -LiteralPath $folder) { throw 'Unexpected preferences write' }

    Assert-Frontend @('preferences','save','spacious','expanded') 0 @('saved preferences')
    Assert-Frontend @('preferences','show') 0 @('spacious','expanded')
    $saved = [IO.File]::ReadAllText($file)
    if ($saved -cne "schema_version: `"1`"`nspacing: `"spacious`"`nlabels: `"expanded`"`n") { throw 'Unexpected preferences schema' }
    Assert-Frontend @('inspect',$frontend) 0 @('Unity engine evidence  unconfirmed', "unconfirmed`r`n`r`nScripting backend evidence")
    @(
        'schema_version: "1"', "run_id: $([guid]::NewGuid())", 'state: preparing',
        ('executable: ' + (ConvertTo-Json -Compress -InputObject $frontend)),
        'process_id: 0', 'process_start_utc_ticks: 0', 'owned_process: false', 'last_error: ""', 'cleanup_complete: false'
    ) | Set-Content -LiteralPath "$folder/session.yaml" -Encoding utf8NoBOM
    Assert-Frontend @('session',$folder) 0 @('Process identifier  0','Stereo pairs submitted  unknown')
    if ([IO.File]::ReadAllText($file) -cne $saved) { throw 'Frontend persisted target information' }

    [IO.File]::WriteAllText("$file.lock",'another writer')
    Assert-Frontend @('preferences','reset') 2 @('Preferences unavailable')
    if ([IO.File]::ReadAllText($file) -cne $saved -or [IO.File]::ReadAllText("$file.lock") -cne 'another writer') {
        throw 'Overwrote locked preferences or lock'
    }
    Remove-Item -LiteralPath "$file.lock"
    Assert-Frontend @('preferences','reset') 0 @('compact','short')
    Assert-Frontend @('inspect',$frontend) 0 @('Engine        unconfirmed')

    foreach ($invalid in @($saved.Replace('"1"','"2"'), $saved.Replace('expanded','invalid'),
                             ($saved + "labels: short`n"), ($saved + "game_path: unknown`n"), 'labels: "')) {
        [IO.File]::WriteAllText($file, $invalid)
        Assert-Frontend @('preferences','show') 2 @('Preferences unavailable')
        Assert-Frontend @('preferences','save','compact','short') 2 @('Preferences unavailable')
        Assert-Frontend @('preferences','reset') 2 @('Preferences unavailable')
        Assert-Frontend @('inspect',$frontend) 0 @('Using built-in display defaults', 'Engine        unconfirmed')
        if ([IO.File]::ReadAllText($file) -cne $invalid) { throw 'Replaced malformed preferences' }
    }
    'PASS display preferences, persistence, isolation, writer conflict, reset and malformed file preservation'
} finally {
    $env:UGEVR_FRONTEND_HOME = $previousHome
    foreach ($path in $file,"$file.lock","$folder/session.yaml") {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    if (Test-Path -LiteralPath $folder) { [IO.Directory]::Delete($folder) }
}
