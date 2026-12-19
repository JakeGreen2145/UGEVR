param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$BuildPlayer
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
$Editor = (Resolve-Path -LiteralPath $Editor).ProviderPath
$managed = Join-Path (Split-Path $Editor -Parent) 'Data\Managed'
$unity = Join-Path $managed 'UnityEngine'
$vendor = Join-Path $repo 'vendor\BepInEx\BepInEx\core'
$injector = Join-Path $repo 'src\bin\Release\net35\UnityVRInjector.dll'
$project = Join-Path $repo ('build\panel-validation-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
Write-Output $project
& dotnet build "$repo\src\UnityVRInjector.csproj" -c Release "-p:GameManaged=$unity"
if ($LASTEXITCODE -ne 0) { throw 'Injector reference build failed. Prepare pinned BepInEx first.' }
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
function Build-ReferenceAssembly($name, $refs, $sources) {
    $options = @($refs | ForEach-Object { "/reference:$_" })
    & $csc /nologo /target:library /warnaserror "/out:$project\$name.dll" @options @sources
    if ($LASTEXITCODE -ne 0) { throw "$name reference build failed" }
}
$core = @("$unity\UnityEngine.dll","$unity\UnityEngine.CoreModule.dll")
Build-ReferenceAssembly PanelValidationHost ($core + @("$vendor\BepInEx.dll",$injector)) @("$PSScriptRoot\PanelValidationHost.cs")
$editorRefs = $core + @("$managed\UnityEditor.dll","$unity\UnityEngine.InputLegacyModule.dll")
Build-ReferenceAssembly EditorReferenceCheck $editorRefs @("$PSScriptRoot\PanelValidationGame.cs","$PSScriptRoot\BuildPanelValidation.cs")
Copy-Item -LiteralPath "$PSScriptRoot\PanelValidationGame.cs" -Destination "$project\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\BuildPanelValidation.cs" -Destination "$project\Assets\Editor"
# Unity 2019.4 ships InputLegacyModule as an engine assembly without a UPM package.
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
if (!$BuildPlayer) { return }
$process = Start-Process -FilePath $Editor -WorkingDirectory $project -WindowStyle Hidden -PassThru -ArgumentList @(
    '-batchmode','-nographics','-quit','-projectPath',('"' + $project + '"'),
    '-executeMethod','BuildPanelValidation.Build','-logFile',('"' + "$project\editor.log" + '"'))
if (!$process.WaitForExit(240000)) {
    $process.Kill()
    throw "Editor timed out. See $project\editor.log"
}
if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath "$project\Player\PanelValidation.exe")) {
    throw "Player build failed. See $project\editor.log"
}
