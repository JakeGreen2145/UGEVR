# Private local WARP fixture. No player, driver, loader or inherited handle.
param([string]$Api = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\PluginAPI')
$ErrorActionPreference = 'Stop'
$repo = (Get-Item "$PSScriptRoot/../..").FullName
$tools = & "$repo/scripts/Resolve-BuildTools.ps1"
$build = New-Item -ItemType Directory -Path "$repo/build/v5-shared-$([guid]::NewGuid().ToString('N'))"
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
Push-Location $build.FullName
try {
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $tools.Include.Split(';')[-1] -Parent) winrt)
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /std:c++17 /EHsc /W4 /WX /MD /O2 "/I$Api" "$PSScriptRoot/Shared.cpp" `
        "$repo/src/D3D12Transfer.cpp" dxgi.lib d3d12.lib OneCore.lib /FeShared.exe
    if ($LASTEXITCODE) { throw 'Shared fixture compilation failed' }
    $required = @{
        'stale-left' = 'Stereo refusal (stale-left) packed 0/1048576 slices 0/1048576 drained'
        'stale-right' = 'Stereo refusal (stale-right) packed 1048576/0 slices 1048576/0 drained'
        'packed-row' = 'Stereo refusal (packed-row) packed 1047552/1047552 slices 1048576/1048576 drained'
        'split-rewind' = 'Stereo refusal (split-rewind) packed 1048576/1048576 slices 1048576/1048576 drained'
        'slot-rewind' = 'Retired slot blocked after writer discontinuity (slot-rewind)'
        'slot-advance' = 'Retired slot blocked after writer discontinuity (slot-advance)'
        'writer-binding' = 'Writer pair substitutions and duplicate import refused, original retired'
        'foreign-read' = 'Foreign completed readback ignored until original retirement'
        'wrong-right' = 'Original readback refused and reconciled (wrong-right) 1048576/8'
        'reader-rewind' = 'Original readback refused and reconciled (reader-rewind) 1048576/1048576'
        'rewind' = 'Writer advance and rewind refused after drain (rewind)'
        'poll-rewind' = 'Writer advance and rewind refused after drain (poll-rewind)'
        'reuse' = 'Shared surface reused after retirement 1200/1201 writer 17/18 retained 8388608 bytes'
    }
    foreach ($mode in 'stale-left','stale-right','packed-row','split-rewind','slot-rewind','slot-advance','writer-binding','foreign-read','wrong-right','reader-rewind','stale','late','rewind','poll-rewind','reuse','unconfirmed','success') {
        $lines = @(& ./Shared.exe $mode)
        if ($LASTEXITCODE) { throw "Shared fixture refused $mode" }
        if ($required.ContainsKey($mode) -and ($lines.Count -ne 1 -or $lines[0] -cne $required[$mode])) {
            throw "Missing shared fixture evidence for $mode"
        }
        $lines
        foreach ($file in 'warp.bgra','warp.json','retirement.json') {
            if ((Test-Path -LiteralPath $file) -ne ($mode -eq 'success')) { throw "Unexpected $mode output for $file" }
        }
    }
    $meta = Get-Content -LiteralPath warp.json -Raw | ConvertFrom-Json
    $proof = Get-Content -LiteralPath retirement.json -Raw | ConvertFrom-Json
    if ($meta.sourcePitch -ne 8448 -or $meta.pitch -ne 8192 -or $meta.frameId -ne 1200 -or
        $meta.ticks -ne 80 -or $meta.luid -cnotmatch '^[0-9a-f]{16}$' -or $meta.luid -eq '0000000000000000' -or
        $proof.generation -ne 1 -or $proof.writer -ne 17 -or $proof.split -ne 1 -or $proof.readback -ne 1 -or
        !$proof.retired -or !$proof.transferComplete -or $proof.uploadPitch -ne 8192 -or
        ($proof.slicePitch -join ',') -ne '4096,4096') { throw 'Missing completion or incorrect footprints' }
    # Independently retained D3D11 WARP pattern for the identical synthetic frame.
    if ((Get-FileHash -LiteralPath warp.bgra).Hash -ne 'ABBFB2664749BACB962E5B59724CE15184287E17978277BE1E37EE01C53D7BB4') {
        throw 'Packed BGRA8 raster mismatch'
    }
    "Retained $($build.FullName)"
} finally {
    Pop-Location
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
}
