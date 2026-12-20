[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Project,
    [string] $Package = "$env:LOCALAPPDATA/Unity/cache/npm/packages.unity.com/com.unity.inputsystem/1.0.2/package.tgz"
)
$ErrorActionPreference = 'Stop'
$projectPath = [IO.Path]::GetFullPath($Project)
if (Test-Path -LiteralPath $projectPath) {
    throw "Fixture preparation requires a new project path."
}
$archive = Get-Item -LiteralPath $Package

$repo = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
New-Item -ItemType Directory -Path $projectPath | Out-Null
$stagedArchive = Join-Path $projectPath "inputsystem-$([guid]::NewGuid().ToString('N')).tgz"
$archiveRead = $null
try {
    [IO.File]::Copy($archive.FullName, $stagedArchive)
    # Keep the staged bytes locked against writes and replacement while tar reads them.
    $archiveRead = [IO.File]::Open($stagedArchive, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    if ((Get-FileHash -InputStream $archiveRead -Algorithm SHA256).Hash -ne
        '44292986F3782E932BA71604C02CC6F17572E89F61C0215E60C09275111A29F4') {
        throw "Input System 1.0.2 archive hash mismatch."
    }
    New-Item -ItemType Directory -Path "$projectPath/Packages/com.unity.inputsystem" | Out-Null
    # Embedded package test assemblies are imported by the editor even though
    # this standalone fixture never runs the package's NUnit suite.
    tar -xf $stagedArchive -C "$projectPath/Packages/com.unity.inputsystem" --strip-components 1 --exclude 'package/Tests' --exclude 'package/Tests/*' --exclude 'package/Tests.meta'
    if ($LASTEXITCODE -ne 0) { throw "Input System archive extraction failed." }
}
finally {
    if ($archiveRead) { $archiveRead.Dispose() }
    if (Test-Path -LiteralPath $stagedArchive) { Remove-Item -LiteralPath $stagedArchive }
}

New-Item -ItemType Directory -Path "$projectPath/Assets/Editor", "$projectPath/ProjectSettings" | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot/LocalRecipient.cs", "$PSScriptRoot/LocalInputProbe.cs",
    "$PSScriptRoot/LocalFeedbackCheck.cs", "$PSScriptRoot/BackendContracts.cs", "$repo/src/PublicOwnedGamepad.cs",
    "$repo/src/PublicOwnedGamepadFeedback.cs", "$PSScriptRoot/LocalVectorScenario.cs",
    "$repo/src/OpenXRLocalDelivery.cs", "$repo/src/OpenXRLocalFeedback.cs" -Destination "$projectPath/Assets"
Set-Content -Encoding Ascii -LiteralPath "$projectPath/Assets/csc.rsp" -Value '-unsafe'
Copy-Item -LiteralPath "$PSScriptRoot/BuildLocalInputPlayer.cs" -Destination "$projectPath/Assets/Editor"
Set-Content -Encoding Ascii -LiteralPath "$projectPath/ProjectSettings/ProjectVersion.txt" -Value 'm_EditorVersion: 2019.4.31f1'
Set-Content -Encoding Ascii -LiteralPath "$projectPath/Packages/manifest.json" -Value @'
{
  "dependencies": {
    "com.unity.inputsystem": "file:com.unity.inputsystem",
    "com.unity.ugui": "1.0.0",
    "com.unity.modules.imgui": "1.0.0",
    "com.unity.modules.jsonserialize": "1.0.0",
    "com.unity.modules.uielements": "1.0.0"
  }
}
'@
Set-Content -Encoding Ascii -LiteralPath "$projectPath/ProjectSettings/ProjectSettings.asset" -Value @'
%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!129 &1
PlayerSettings:
  serializedVersion: 20
  companyName: UGEVR
  productName: UGEVR Local Input Fixture
  scriptingRuntimeVersion: 1
  apiCompatibilityLevelPerPlatform:
    Standalone: 3
  apiCompatibilityLevel: 3
  enableNativePlatformBackendsForNewInputSystem: 1
  disableOldInputManagerSupport: 1
'@
Write-Output $projectPath
