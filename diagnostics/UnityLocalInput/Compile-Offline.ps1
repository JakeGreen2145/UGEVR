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
$output = "$projectPath/OfflineCompile"
if (-not (Test-Path -LiteralPath "$inputSource/Unity.InputSystem.asmdef")) {
    throw "Prepare the pinned local package first."
}
$dotnet = (Get-Command dotnet -CommandType Application).Source
$sdk = & $dotnet --version
if ($LASTEXITCODE -ne 0) { throw "A .NET SDK is required." }
$compiler = "$(Split-Path $dotnet)/sdk/$sdk/Roslyn/bincore/csc.dll"
New-Item -ItemType Directory -Path $output -Force | Out-Null

$common = @('/nologo', '/target:library', '/unsafe', '/nostdlib', '/langversion:7.3',
    '/define:UNITY_2019_4_OR_NEWER,UNITY_2019_3_OR_NEWER,UNITY_2019_2_OR_NEWER,UNITY_2019_1_OR_NEWER,UNITY_2018_4_OR_NEWER,UNITY_STANDALONE_WIN,UNITY_64')
$common += Get-ChildItem "$managed/UnityEngine/UnityEngine*.dll", "$mono/*.dll",
    "$mono/Facades/*.dll" | ForEach-Object { '/reference:"' + $_.FullName + '"' }

function Invoke-Compile($Assembly, $Sources, $References) {
    $response = "$output/$Assembly.rsp"
    $arguments = $common + @("/out:`"$output/$Assembly.dll`"")
    $arguments += $References | ForEach-Object { '/reference:"' + $_ + '"' }
    $arguments += $Sources | ForEach-Object { '"' + $_.FullName + '"' }
    $arguments | Set-Content -LiteralPath $response -Encoding UTF8
    & $dotnet $compiler "@$response"
    if ($LASTEXITCODE -ne 0) { throw "$Assembly offline compilation failed." }
}

# Unity's engine assembly grants internal access to this exact assembly name.
Invoke-Compile 'Unity.InputSystem' (Get-ChildItem $inputSource -Recurse -Filter '*.cs') @()
Invoke-Compile 'LocalInputFixture' (Get-ChildItem "$projectPath/Assets/*.cs") @("$output/Unity.InputSystem.dll")
$editorRefs = @("$output/LocalInputFixture.dll", "$output/Unity.InputSystem.dll")
$editorRefs += Get-ChildItem "$managed/UnityEngine/UnityEditor*.dll", "$managed/UnityEditor*.dll" |
    Select-Object -ExpandProperty FullName -Unique
Invoke-Compile 'LocalInputEditor' (Get-ChildItem "$projectPath/Assets/Editor/*.cs") $editorRefs
