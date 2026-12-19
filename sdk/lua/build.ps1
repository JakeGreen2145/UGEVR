param([switch]$Tests)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$out = New-Item -Force -ItemType Directory "$root\build\LuaPose"
$archive = "$out\lua-5.4.8.tar.gz"
if (!(Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -UseBasicParsing https://www.lua.org/ftp/lua-5.4.8.tar.gz -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne
    '4f18ddae154e793e46eeab727c59ef1c0c0c2b744e7b94219710d76f530629ae') {
    throw "Lua source digest mismatch. Replace $archive"
}
$work = New-Item -ItemType Directory "$out\$([guid]::NewGuid())"
Push-Location $work.FullName
try {
    tar.exe -xf $archive
    if ($LASTEXITCODE) { throw 'Lua extraction failed' }
    $lua = 'lua-5.4.8\src'
    $core = 'api code ctype debug do dump func gc lex mem object opcodes parser state string table tm undump vm zio auxlib'.Split(' ')
    $sources = $core | ForEach-Object { "$lua\l$_.c" }
    cl.exe /nologo /O2 /TC /c $sources
    if ($LASTEXITCODE) { throw 'Lua compilation failed' }
    $flags = '/nologo','/O2','/W4','/WX','/UNDEBUG','/std:c++17','/EHs',"/I$root\sdk\include"
    cl.exe @flags /c "/I$lua" "$PSScriptRoot\Script.cpp"
    if ($LASTEXITCODE) { throw 'Client compilation failed' }
    $objects = (Get-ChildItem *.obj).Name
    # Independent consumer DLL. The injector supplies the only publisher.
    cl.exe @flags /LD "$PSScriptRoot\Adapter.cpp" @objects "/Fe:$out\UGEVRLuaPose.dll"
    if ($LASTEXITCODE) { throw 'Lua adapter compilation failed' }
    function Build-PoseHost($source, $name) {
        cl.exe @flags "/I$root\sdk\host" "/I$PSScriptRoot" "$root\sdk\host\PosePublisher.cpp" $source @objects "/Fe:$out\$name.exe"
        if ($LASTEXITCODE) { throw "$name compilation failed" }
    }
    Build-PoseHost "$PSScriptRoot\main.cpp" 'pose'
    if ($Tests) {
        Build-PoseHost "$root\tests\LuaPose\test.cpp" 'test'
        & "$out\test.exe"
        if ($LASTEXITCODE) { throw 'Lua tests failed' }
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
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
