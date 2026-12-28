param(
    [Parameter(Mandatory)][string]$Name,
    [string[]]$Sources = @($Name),
    [string[]]$Libraries = @(),
    [hashtable]$Toolchain = @{}
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @Toolchain
$inputs = @($Sources | ForEach-Object { Join-Path $repo "src\$_.cpp" })
$inputs += Join-Path $repo "tests\native\${Name}Contract.cpp"
$exe = "${Name}Contract.exe"
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    if ($Libraries.Count) {
        # The D3D contracts use WRL's ComPtr from the SDK's sibling winrt directory.
        $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
        $env:INCLUDE += ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    }
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD "/Fe$exe" @Libraries @inputs
    if ($LASTEXITCODE) { throw "$Name contract compilation failed ($LASTEXITCODE)." }
    & ".\$exe"
    if ($LASTEXITCODE) { throw "$Name contract failed ($LASTEXITCODE)." }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
