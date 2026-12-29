#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageRoot)
$ErrorActionPreference = 'Stop'
$controller = (Resolve-Path -LiteralPath (Join-Path $PackageRoot 'controller')).Path
$repo = Split-Path $PSScriptRoot -Parent
$fixture = [IO.Directory]::CreateTempSubdirectory('UGEVR desktop launch ').FullName
$player = Join-Path $fixture 'Synthetic Game'
$checks = Join-Path $fixture 'checks'
$data = Join-Path $fixture 'data'
$previousHome = $env:UGEVR_FRONTEND_HOME
$previousPath = $env:PATH
try {
    & python -B (Join-Path $PSScriptRoot 'create_install_player.py') $player
    if ($LASTEXITCODE) { throw 'Could not stage the synthetic Mono markers.' }
    & dotnet build (Join-Path $repo 'controller/checks/UGEVR.Controller.Checks') -c Release -o $checks
    if ($LASTEXITCODE) { throw 'Could not build the synthetic player.' }
    Copy-Item -LiteralPath (Join-Path $checks 'UGEVR.Controller.Checks.exe') -Destination (Join-Path $player 'Example.exe') -Force
    foreach ($suffix in '.dll','.runtimeconfig.json','.deps.json') {
        Copy-Item -LiteralPath (Join-Path $checks ('UGEVR.Controller.Checks' + $suffix)) -Destination $player
    }
    [IO.File]::WriteAllText((Join-Path $player 'save.fixture'), 'preserve this save')
    $env:UGEVR_FRONTEND_HOME = Join-Path $data 'Frontend'
    $null = New-Item -ItemType Directory -Path $env:UGEVR_FRONTEND_HOME
    $game = @{ Executable = (Join-Path $player 'Example.exe'); GameId = 'steam:100' }
    @{ Games = @($game); Selected = $null } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $env:UGEVR_FRONTEND_HOME 'library.json')
    $env:PATH = ($previousPath -split ';' | Where-Object {
        $_ -and !(Test-Path -LiteralPath (Join-Path $_.Trim('"') 'pwsh.exe') -PathType Leaf)
    }) -join ';'
    if (Get-Command pwsh.exe -CommandType Application -ErrorAction SilentlyContinue) {
        throw 'Desktop lifecycle must run without pwsh.exe on PATH.'
    }
    'SAVE personal 0' | & (Join-Path $controller 'UGEVR.Frontend.Cli.exe') edit-profile --storage-root (Join-Path $data 'profiles') --game-id $game.GameId --scope personal --setting Tracking.UnitsPerMeter --value 2
    if ($LASTEXITCODE) { throw 'Could not save the synthetic player profile.' }
    & dotnet run --project (Join-Path $PSScriptRoot 'DesktopLaunchLifecycle') -c Release -- $controller $data $player
    if ($LASTEXITCODE) { throw 'Packaged desktop lifecycle failed.' }
} catch {
    Write-Warning "Retained failed desktop fixture at $fixture"
    throw
} finally {
    $env:UGEVR_FRONTEND_HOME = $previousHome
    $env:PATH = $previousPath
}
Remove-Item -LiteralPath $fixture -Recurse -Force
