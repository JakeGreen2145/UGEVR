[CmdletBinding(DefaultParameterSetName='Standalone')]
param(
    [Parameter(ParameterSetName='Standalone')][switch]$Tests,
    [Parameter(ParameterSetName='Standalone')][switch]$Actions,
    [Parameter(ParameterSetName='Standalone')][switch]$HandExample,
    [Parameter(Mandatory, ParameterSetName='Contributor')][string]$ContributorArchive,
    [Parameter(Mandatory, ParameterSetName='Contributor')][string]$ContributorOutput,
    [Parameter(Mandatory, ParameterSetName='Contributor')][string]$Compiler,
    [Parameter(Mandatory, ParameterSetName='Contributor')][string]$PathMapRoot,
    [Parameter(Mandatory, ParameterSetName='Contributor')][string]$Tar
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$contributor = $PSCmdlet.ParameterSetName -eq 'Contributor'
$nativeFlags = @()
if ($contributor) {
    $out = Get-Item -LiteralPath $ContributorOutput
    $work = New-Item -ItemType Directory -Path (Join-Path $out.Parent.FullName 'lua-compile')
    $archive = Join-Path $work.FullName 'lua-5.4.8.tar.gz'
    Copy-Item -LiteralPath $ContributorArchive -Destination $archive
    $nativeFlags = '/Z7','/experimental:deterministic',"/pathmap:$PathMapRoot=/_/ugevr"
} else {
    $out = New-Item -Force -ItemType Directory "$root\build\LuaPose"
    $archive = "$out\lua-5.4.8.tar.gz"
    $Compiler = 'cl.exe'
    $Tar = 'tar.exe'
    if (!(Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -UseBasicParsing https://www.lua.org/ftp/lua-5.4.8.tar.gz -OutFile $archive
    }
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne
    '4f18ddae154e793e46eeab727c59ef1c0c0c2b744e7b94219710d76f530629ae') {
    throw "Lua source digest mismatch. Replace $archive"
}
if (!$contributor) {
    $work = New-Item -ItemType Directory -Path (Join-Path $out.FullName ([guid]::NewGuid().ToString()))
}
Push-Location $work.FullName
try {
    & $Tar -xf $archive
    if ($LASTEXITCODE) { throw 'Lua extraction failed' }
    $lua = 'lua-5.4.8\src'
    $core = 'api code ctype debug do dump func gc lex mem object opcodes parser state string table tm undump vm zio auxlib'.Split(' ')
    $sources = $core | ForEach-Object { "$lua\l$_.c" }
    & $Compiler /nologo /O2 /TC /c @nativeFlags $sources
    if ($LASTEXITCODE) { throw 'Lua compilation failed' }
    $flags = '/nologo','/O2','/W4','/WX','/UNDEBUG','/std:c++17','/EHs',"/I$root\sdk\include"
    & $Compiler @flags @nativeFlags /c "/I$lua" "$PSScriptRoot\Script.cpp"
    if ($LASTEXITCODE) { throw 'Client compilation failed' }
    $objects = (Get-ChildItem *.obj | Sort-Object Name).Name
    if ($HandExample) {
        & $Compiler @flags /LD "/I$lua" "/I$PSScriptRoot" "$root\sdk\examples\lua-hand\Hand.cpp" @objects "/Fe:$out\UGEVRLuaHand.dll"
        if ($LASTEXITCODE) { throw 'Lua hand example compilation failed' }
    }
    if ($Actions) {
        & $Compiler @flags /LD "/I$lua" "$PSScriptRoot\ActionAdapter.cpp" @objects "/Fe:$out\UGEVRLuaActions.dll"
        if ($LASTEXITCODE) { throw 'Lua action adapter compilation failed' }
    }
    if ($contributor) {
        & $Compiler @flags @nativeFlags "/I$root\sdk\host" "/I$PSScriptRoot" "$root\sdk\host\PosePublisher.cpp" "$PSScriptRoot\main.cpp" @objects "/Fe:$out\lua-pose.exe" /link /MACHINE:X64 /Brepro /DEBUG:FULL /OPT:REF /OPT:ICF /PDBALTPATH:lua-pose.pdb
        if ($LASTEXITCODE) { throw 'Offline Lua pose example compilation failed' }
        Copy-Item -LiteralPath "$PSScriptRoot\height.lua" -Destination $out
        Copy-Item -LiteralPath 'lua-5.4.8\doc\readme.html' -Destination "$out\Lua-5.4.8-notices.html"
        return
    }
    # Independent consumer DLL. The injector supplies the only publisher.
    & $Compiler @flags /LD "$PSScriptRoot\Adapter.cpp" @objects "/Fe:$out\UGEVRLuaPose.dll"
    if ($LASTEXITCODE) { throw 'Lua adapter compilation failed' }
    function Build-PoseHost($source, $name) {
        & $Compiler @flags "/I$root\sdk\host" "/I$PSScriptRoot" "$root\sdk\host\PosePublisher.cpp" $source @objects "/Fe:$out\$name.exe"
        if ($LASTEXITCODE) { throw "$name compilation failed" }
    }
    Build-PoseHost "$PSScriptRoot\main.cpp" 'pose'
    if ($Tests) {
        Build-PoseHost "$root\tests\LuaPose\test.cpp" 'test'
        & "$out\test.exe"
        if ($LASTEXITCODE) { throw 'Lua tests failed' }
        Build-PoseHost "$PSScriptRoot\Stereo.cpp" 'stereo'
        & "$out\stereo.exe" --approved-fixture
        if ($LASTEXITCODE) { throw 'Lua stereo isolation failed' }
        foreach ($mode in '--off','--startup','--manual') {
            $arguments = @($mode)
            if ($mode -ne '--off') { $arguments += 'demo', "$PSScriptRoot\height.lua" }
            $lines = @(& "$out\pose.exe" @arguments)
            if ($LASTEXITCODE) { throw "$mode failed" }
            if ($mode -eq '--off') {
                if ($lines.Count -ne 1 -or $lines[0] -ne 'disabled') { throw 'Unexpected activation' }
            } elseif ($lines.Count -ne 2 -or $lines[0] -notmatch ' value=0$' -or
                      $lines[1] -notmatch ' value=0\.25$') { throw "$mode incorrect height" }
            $lines
        }
    }
} finally {
    Pop-Location
    if (!$contributor) {
        $resolved = Get-Item -LiteralPath $work.FullName -Force
        if ($resolved.Parent.FullName -ne $out.FullName -or ($resolved.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unsafe Lua scratch directory cleanup.'
        }
        Remove-Item -LiteralPath $resolved.FullName -Recurse -Force
    }
}
