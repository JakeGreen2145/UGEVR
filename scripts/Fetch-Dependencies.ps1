$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$archive = Join-Path $repo 'downloads\BepInEx_win_x64_5.4.23.5.zip'
New-Item -ItemType Directory -Force -Path (Split-Path $archive -Parent) | Out-Null
if (-not (Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -UseBasicParsing 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip' -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne '82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4') {
    throw 'Unexpected BepInEx archive digest.'
}
& "$PSScriptRoot/Restore-VrSdk.ps1" -Fetch
Expand-Archive -LiteralPath $archive -DestinationPath (Join-Path $repo 'vendor\BepInEx') -Force
Write-Output 'Prepared BepInEx 5.4.23.5 and verified the OpenVR and OpenXR SDK files.'
