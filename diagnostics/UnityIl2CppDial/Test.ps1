param([string]$Managed = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$out = (New-Item -ItemType Directory -Path "$repo\build\DialChecks\$([Guid]::NewGuid().ToString('N'))").FullName
& "$PSScriptRoot\Stage.ps1" -Destination "$out\ReferenceOnly"
$assets = "$out\ReferenceOnly\Assets"
$player = (Get-ChildItem -LiteralPath $assets -Filter '*.cs').FullName
$refs = @("/reference:$Managed\UnityEngine\UnityEngine.dll","/reference:$Managed\UnityEngine\UnityEngine.CoreModule.dll")
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /warnaserror /target:library /define:ENABLE_IL2CPP "/out:$out\Assembly-CSharp.dll" @refs @player
if ($LASTEXITCODE) { throw 'Player reference compilation failed' }
& $csc /nologo /warnaserror /target:library /define:UNITY_EDITOR "/out:$out\EditorCheck.dll" @refs "/reference:$Managed\UnityEditor.dll" @player "$assets\Editor\BuildDial.cs"
if ($LASTEXITCODE) { throw 'Editor reference compilation failed' }
Write-Host 'REFERENCE ONLY player and editor sources compiled.'
& dotnet run --project "$PSScriptRoot\Controls.csproj" -c Release -p:NuGetAudit=false -- "$out\Assembly-CSharp.dll" "$assets\link.xml"
if ($LASTEXITCODE) { throw 'Offline unload controls failed' }
& python -B "$PSScriptRoot\test_verify.py"
if ($LASTEXITCODE) { throw 'Trace controls failed' }
