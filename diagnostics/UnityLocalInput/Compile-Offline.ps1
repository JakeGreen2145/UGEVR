[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Project,
    [string] $Editor = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor'
)
$ErrorActionPreference = 'Stop'
$projectPath = (Resolve-Path -LiteralPath $Project).Path
$inputSource = "$projectPath/Packages/com.unity.inputsystem/InputSystem"
$mono = "$Editor/Data/MonoBleedingEdge/lib/mono/4.7.1-api"
$managed = "$Editor/Data/Managed"
$builtIn = "$Editor/Data/Resources/PackageManager/BuiltInPackages"
$dependencies = (Get-Content -Raw -LiteralPath "$projectPath/Packages/manifest.json" | ConvertFrom-Json).dependencies
$playerSettings = Get-Content -Raw -LiteralPath "$projectPath/ProjectSettings/ProjectSettings.asset"
$output = "$projectPath/OfflineCompile"
if ($playerSettings -notmatch '(?m)^  apiCompatibilityLevelPerPlatform:\r?\n    Standalone: 3\r?$' -or
    $playerSettings -notmatch '(?m)^  apiCompatibilityLevel: 3\r?$') {
    throw "Expected the staged .NET 4.x API compatibility profile before compiling against its references."
}
if (-not (Test-Path -LiteralPath "$inputSource/Unity.InputSystem.asmdef")) {
    throw "Prepare the pinned local package first."
}
$dotnet = (Get-Command dotnet -CommandType Application).Source
$sdk = & $dotnet --version
if ($LASTEXITCODE -ne 0) { throw "A .NET SDK is required." }
$compiler = "$(Split-Path $dotnet)/sdk/$sdk/Roslyn/bincore/csc.dll"
New-Item -ItemType Directory -Path $output -Force | Out-Null

$common = @('/nologo', '/target:library', '/unsafe', '/nostdlib', '/langversion:7.3',
    '/define:NET_4_6,UNITY_2019_4_OR_NEWER,UNITY_2019_3_OR_NEWER,UNITY_2019_2_OR_NEWER,UNITY_2019_1_OR_NEWER,UNITY_2018_4_OR_NEWER,UNITY_STANDALONE,UNITY_STANDALONE_WIN,UNITY_64')
$unityRefs = Get-ChildItem "$managed/UnityEngine/UnityEngine*.dll" | Where-Object {
    $_.Name -ne 'UnityEngine.UIElementsModule.dll' -or $dependencies.'com.unity.modules.uielements' -eq '1.0.0'
}
$common += ($unityRefs + @(Get-ChildItem "$mono/*.dll", "$mono/Facades/*.dll")) |
    ForEach-Object { '/reference:"' + $_.FullName + '"' }

function Invoke-Compile($Directory, $Assembly, $Sources, $References, $Defines) {
    $response = "$Directory/$Assembly.rsp"
    $arguments = $common + @("/out:`"$Directory/$Assembly.dll`"")
    if ($Defines) { $arguments += "/define:$Defines" }
    $arguments += $References | ForEach-Object { '/reference:"' + $_ + '"' }
    $arguments += $Sources | ForEach-Object { '"' + $_.FullName + '"' }
    $arguments | Set-Content -LiteralPath $response -Encoding UTF8
    & $dotnet $compiler "@$response"
    if ($LASTEXITCODE -ne 0) { throw "$Assembly offline compilation failed." }
}

$editorRefs = Get-ChildItem "$managed/UnityEngine/UnityEditor*.dll", "$managed/UnityEditor*.dll" |
    Select-Object -ExpandProperty FullName -Unique
$uiSources = Get-ChildItem "$builtIn/com.unity.ugui/Runtime" -Recurse -Filter '*.cs'
$inputSources = Get-ChildItem $inputSource -Recurse -Filter '*.cs'
$fixtureSources = Get-ChildItem "$projectPath/Assets/*.cs"
foreach ($target in @('Player', 'Editor')) {
    $directory = "$output/$target"
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $references = @()
    $defines = 'UNITY_INPUT_SYSTEM_ENABLE_UI'
    if ($target -eq 'Editor') {
        $references = $editorRefs
        $defines += ',UNITY_EDITOR,UNITY_EDITOR_WIN'
    }
    Invoke-Compile $directory 'UnityEngine.UI' $uiSources $references $defines
    # Unity's engine assembly grants internal access to this exact assembly name.
    Invoke-Compile $directory 'Unity.InputSystem' $inputSources ($references + "$directory/UnityEngine.UI.dll") $defines
    Invoke-Compile $directory 'LocalInputFixture' $fixtureSources ($references + "$directory/Unity.InputSystem.dll") $defines
}
$editorOutput = "$output/Editor"
$fixtureEditorRefs = $editorRefs + "$editorOutput/LocalInputFixture.dll" + "$editorOutput/Unity.InputSystem.dll"
Invoke-Compile $editorOutput 'LocalInputEditor' (Get-ChildItem "$projectPath/Assets/Editor/*.cs") $fixtureEditorRefs 'UNITY_EDITOR,UNITY_EDITOR_WIN'
