#requires -Version 5.1
# Verify by default. Network access is explicit and never needed by the offline build.
[CmdletBinding(DefaultParameterSetName='Verify')]
param(
    [Parameter(ParameterSetName='Download')][switch]$Fetch,
    [Parameter(Mandatory,ParameterSetName='Copy')][string]$FromVendor
)
$ErrorActionPreference = 'Stop'
$vendor = Join-Path (Split-Path $PSScriptRoot -Parent) 'vendor'
$files = Get-Content -Raw -LiteralPath (Join-Path $vendor 'vr-sdk.json') | ConvertFrom-Json
function Test-SdkFile($Path, $Digest) {
    (Test-Path -LiteralPath $Path -PathType Leaf) -and
        ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Digest)
}
foreach ($file in $files) {
    $target = Join-Path $vendor $file.path
    if (Test-SdkFile $target $file.sha256) { continue }
    if (!$Fetch -and !$FromVendor) {
        throw "Missing or changed $($file.path). Run scripts/Fetch-Dependencies.ps1 first."
    }
    [void][IO.Directory]::CreateDirectory((Split-Path $target -Parent))
    $pending = "$target.$([guid]::NewGuid()).tmp"
    try {
        if ($Fetch) {
            Invoke-WebRequest -UseBasicParsing -Uri $file.source -OutFile $pending
        } else {
            Copy-Item -LiteralPath (Join-Path $FromVendor $file.path) -Destination $pending
        }
        if (!(Test-SdkFile $pending $file.sha256)) { throw "SDK digest mismatch for $($file.path)" }
        Move-Item -LiteralPath $pending -Destination $target -Force
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    }
}
