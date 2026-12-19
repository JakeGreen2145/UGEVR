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
if ((Get-FileHash -LiteralPath $archive.FullName -Algorithm SHA256).Hash -ne
    '44292986F3782E932BA71604C02CC6F17572E89F61C0215E60C09275111A29F4') {
    throw "Input System 1.0.2 archive hash mismatch."
}

$repo = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
New-Item -ItemType Directory -Path "$projectPath/Assets/Editor", "$projectPath/Packages/com.unity.inputsystem",
    "$projectPath/ProjectSettings" | Out-Null
tar -xf $archive.FullName -C "$projectPath/Packages/com.unity.inputsystem" --strip-components 1
if ($LASTEXITCODE -ne 0) { throw "Input System archive extraction failed." }

Copy-Item -LiteralPath "$PSScriptRoot/LocalRecipient.cs", "$PSScriptRoot/LocalInputProbe.cs",
    "$PSScriptRoot/BackendContracts.cs", "$repo/src/PublicOwnedGamepad.cs",
    "$repo/src/PublicOwnedGamepadFeedback.cs" -Destination "$projectPath/Assets"
Copy-Item -LiteralPath "$PSScriptRoot/BuildLocalInputPlayer.cs" -Destination "$projectPath/Assets/Editor"
Set-Content -Encoding Ascii -LiteralPath "$projectPath/ProjectSettings/ProjectVersion.txt" -Value 'm_EditorVersion: 2019.4.31f1'
Set-Content -Encoding Ascii -LiteralPath "$projectPath/Packages/manifest.json" -Value @'
{
  "dependencies": {
    "com.unity.inputsystem": "file:com.unity.inputsystem",
    "com.unity.ugui": "1.0.0",
    "com.unity.modules.imgui": "1.0.0",
    "com.unity.modules.jsonserialize": "1.0.0"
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
  enableNativePlatformBackendsForNewInputSystem: 1
  disableOldInputManagerSupport: 1
'@
Write-Output $projectPath
