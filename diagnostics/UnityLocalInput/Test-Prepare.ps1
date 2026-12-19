[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Scratch,
    [string] $Package = "$env:LOCALAPPDATA/Unity/cache/npm/packages.unity.com/com.unity.inputsystem/1.0.2/package.tgz"
)
$ErrorActionPreference = 'Stop'
$scratchPath = [IO.Path]::GetFullPath($Scratch)
New-Item -ItemType Directory -Path $scratchPath | Out-Null
$source = Join-Path $scratchPath 'source.tgz'
$goodProject = Join-Path $scratchPath 'good'
$badProject = Join-Path $scratchPath 'bad'
Copy-Item -LiteralPath $Package -Destination $source
$tarExecutable = (Get-Command tar -CommandType Application).Source

function tar {
    if ($args[0] -ne '-xf' -or (Split-Path -Parent $args[1]) -ne $goodProject) {
        throw 'Extraction must read the private project archive.'
    }
    # Simulate cache replacement just as the extractor opens its input.
    [IO.File]::WriteAllText($source, 'replacement')
    & $tarExecutable @args
    Set-Variable -Name LASTEXITCODE -Scope 1 -Value $LASTEXITCODE
}

& "$PSScriptRoot/Prepare.ps1" -Project $goodProject -Package $source | Out-Null
$manifest = Get-Content -Raw -LiteralPath "$goodProject/Packages/com.unity.inputsystem/package.json" | ConvertFrom-Json
if ($manifest.version -ne '1.0.2' -or (Get-Content -Raw -LiteralPath $source) -ne 'replacement') {
    throw 'Cache replacement test did not extract the pinned archive.'
}
$dependencies = (Get-Content -Raw -LiteralPath "$goodProject/Packages/manifest.json" | ConvertFrom-Json).dependencies
if ($dependencies.'com.unity.modules.uielements' -ne '1.0.0') {
    throw 'Prepared project must enable the editor UIElements module.'
}
$embeddedPackage = "$goodProject/Packages/com.unity.inputsystem"
if ((Test-Path -LiteralPath "$embeddedPackage/Tests") -or (Test-Path -LiteralPath "$embeddedPackage/Tests.meta")) {
    throw 'Prepared project must exclude the embedded package NUnit suite.'
}
if (-not (Test-Path -LiteralPath "$embeddedPackage/InputSystem/Unity.InputSystem.asmdef")) {
    throw 'Prepared project must retain the production package assembly.'
}

try {
    & "$PSScriptRoot/Prepare.ps1" -Project $badProject -Package $source | Out-Null
    throw 'Unpinned archive was accepted.'
}
catch {
    if ($_.Exception.Message -ne 'Input System 1.0.2 archive hash mismatch.') { throw }
}
if (Test-Path -LiteralPath "$badProject/Packages") { throw 'Unpinned archive was extracted.' }
foreach ($project in @($goodProject, $badProject)) {
    if (Get-ChildItem -LiteralPath $project -Filter '*.tgz') { throw 'Staged archive was retained.' }
}
Write-Output 'Preparation checks passed: cache replacement isolated, unpinned archive refused, UIElements pinned, NUnit suite omitted.'
