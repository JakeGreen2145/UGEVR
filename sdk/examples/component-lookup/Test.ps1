param([string]$UnityManaged = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed\UnityEngine')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$out = New-Item -ItemType Directory -Path "$repo\build\ComponentLookup\$([Guid]::NewGuid().ToString('N'))"
& "$PSScriptRoot\Stage.ps1" -Destination "$($out.FullName)\Assets"
$sources = (Get-ChildItem -LiteralPath "$($out.FullName)\Assets" -Filter '*.cs').FullName
$refs = @("/reference:$UnityManaged\UnityEngine.dll","/reference:$UnityManaged\UnityEngine.CoreModule.dll")
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /target:library "/out:$($out.FullName)\Assembly-CSharp.dll" @refs @sources
if ($LASTEXITCODE) { throw 'Unity reference compilation failed' }
Write-Host 'Component probe compiled against Unity references only.'
& dotnet run --project "$PSScriptRoot\Lookup.csproj" -c Release -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Offline component checks failed' }
