param([string]$UnityManaged = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed\UnityEngine')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$out = (New-Item -ItemType Directory -Path "$repo\build\MonoDial\$([Guid]::NewGuid().ToString('N'))").FullName
& "$PSScriptRoot\Stage.ps1" -Destination "$out\Assets"
$player = (Get-ChildItem -LiteralPath "$out\Assets" -Filter '*.cs').FullName
$refs = @("/reference:$UnityManaged\UnityEngine.dll","/reference:$UnityManaged\UnityEngine.CoreModule.dll")
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
foreach ($mode in 'ENABLE_MONO','ENABLE_IL2CPP','UNITY_EDITOR') {
    & $csc /nologo /warnaserror /target:library "/define:$mode" "/out:$out\$mode.dll" @refs @player
    if ($LASTEXITCODE) { throw "Reference compilation failed for $mode" }
}
Write-Host 'REFERENCE ONLY Mono component and unsupported branches compiled.'
& dotnet run --project "$PSScriptRoot\MonoChecks.csproj" -c Release -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Offline Mono workflow failed' }
