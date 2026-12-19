$ErrorActionPreference = 'Stop'
$sdk = (Resolve-Path "$PSScriptRoot\..\..").Path
$out = New-Item -ItemType Directory -Path "$sdk\..\build\NativeExtension\$([guid]::NewGuid().ToString('N'))"
Push-Location -LiteralPath $out.FullName
try {
    $flags = '/nologo','/O2','/W4','/WX','/MT',"/I$sdk\include"
    & cl.exe @flags /LD /TC "$PSScriptRoot\extension.c" /Fe:ApprovedPoseFixture.dll
    if ($LASTEXITCODE) { throw 'Extension build failed' }
    $pin = (Get-FileHash -LiteralPath ApprovedPoseFixture.dll -Algorithm SHA256).Hash
    $bytes = $pin -replace '(..)', '0x$1,'
    Set-Content approved.h "constexpr unsigned char approved[] = {$bytes};" -Encoding Ascii
    & cl.exe @flags /EHs /std:c++17 /I. "/I$sdk\host" "$sdk\host\PosePublisher.cpp" "$PSScriptRoot\host.cpp" crypt32.lib /Fe:fixture.exe
    if ($LASTEXITCODE) { throw 'Host build failed' }
    & .\fixture.exe
    if ($LASTEXITCODE -ne 2) { throw 'Expected explicit opt-in' }
    & .\fixture.exe --approved-fixture extra
    if ($LASTEXITCODE -ne 2) { throw 'Unexpected argument accepted' }
    Rename-Item -LiteralPath ApprovedPoseFixture.dll -NewName held.bin
    & .\fixture.exe --approved-fixture
    if ($LASTEXITCODE -ne 3) { throw 'Missing module accepted' }
    # Only inert text is placed at the expected path for this negative control.
    Set-Content ApprovedPoseFixture.dll 'unapproved' -Encoding Ascii
    & .\fixture.exe --approved-fixture
    if ($LASTEXITCODE -ne 3) { throw 'Unapproved file accepted' }
    Rename-Item -LiteralPath ApprovedPoseFixture.dll -NewName refused.txt
    Rename-Item -LiteralPath held.bin -NewName ApprovedPoseFixture.dll
    & .\fixture.exe --approved-fixture
    if ($LASTEXITCODE) { throw "Extension lifecycle failed ($LASTEXITCODE)" }
    if ((Get-FileHash -LiteralPath ApprovedPoseFixture.dll).Hash -ne $pin) { throw 'Fixture changed' }
} finally {
    Pop-Location
}
