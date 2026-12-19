$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Read-UnityMatchedDepthEvidence.ps1"

$engine = 'Initialize engine version: 2019.4.31f1 (bd5abf232a62)'
$warp = 'MATCHED_DEPTH_DEVICE api=Direct3D11 vendor=1414 device=008c renderer=Microsoft Basic Render Driver'
$pass = 'MATCHED_DEPTH_PASS pairs=3 resize=1 stale=3 failureRetry=1 effects=7'
$log = New-TemporaryFile

function Assert-Refusal([string]$Expected, [scriptblock]$Read) {
    try { $null = & $Read }
    catch {
        if ($_.Exception.Message -notlike "*$Expected*") { throw }
        return
    }
    throw "Expected refusal containing $Expected"
}

try {
    $shader = 'OPENXR_PROBE_DEPTH_SHADER stage=editor api=Direct3D11 shader=Unlit/Color passes=1 renderer=Test adapter '
    $shader | Set-Content -LiteralPath $log.FullName -Encoding ascii
    $editor = Read-OpenXRDepthShader $log.FullName editor
    if ($editor.renderer -cne 'Test adapter' -or $editor.passes -ne 1) { throw 'Editor shader evidence lost' }
    $player = $shader.Replace('editor','player').Replace('Test adapter','Microsoft Basic Render Driver')
    $player | Set-Content -LiteralPath $log.FullName -Encoding ascii
    $null = Read-OpenXRDepthShader $log.FullName player
    foreach ($bad in $shader.Replace('Direct3D11','Null'), $shader.Replace('passes=1','passes=0'),
        $shader.Replace('Unlit/Color','Hidden/InternalErrorShader'), $player) {
        $bad | Set-Content -LiteralPath $log.FullName -Encoding ascii
        Assert-Refusal 'pass record' { Read-OpenXRDepthShader $log.FullName editor }
    }
    $player.Replace('Microsoft Basic Render Driver','Test adapter') | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'WARP player' { Read-OpenXRDepthShader $log.FullName player }
    @($shader,$shader) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'pass record' { Read-OpenXRDepthShader $log.FullName editor }
    @($engine, $warp, $pass) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    $result = Read-MatchedDepthPlayerEvidence $log.FullName
    if ($result.engine.version -cne '2019.4.31f1' -or $result.engine.revision -cne 'bd5abf232a62' -or
        $result.device.api -cne 'Direct3D11' -or $result.device.vendorId -cne '1414' -or
        $result.device.deviceId -cne '008c' -or $result.device.renderer -cne 'Microsoft Basic Render Driver') {
        throw 'Selected engine or device identity was lost'
    }
    @($engine, ($warp + ' '), ($pass + ' ')) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    $padded = Read-MatchedDepthPlayerEvidence $log.FullName
    if ($padded.device.renderer -cne $result.device.renderer) {
        throw 'Unity log padding changed the selected renderer identity'
    }
    @($engine, ($warp + ' extra'), $pass) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'device record' { Read-MatchedDepthPlayerEvidence $log.FullName }
    @($engine, $warp, ($pass + ' extra')) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'fixture result' { Read-MatchedDepthPlayerEvidence $log.FullName }
    @($engine.Replace('31f1', '30f1'), $warp, $pass) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'engine record' { Read-MatchedDepthUnityIdentity $log.FullName }
    @($engine.Replace('bd5abf232a62', 'aaaaaaaaaaaa'), $warp, $pass) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'engine record' { Read-MatchedDepthPlayerEvidence $log.FullName }
    $hardware = 'MATCHED_DEPTH_DEVICE api=Direct3D11 vendor=10de device=2206 renderer=NVIDIA GeForce RTX 3080'
    @($engine, 'Adapter enumerated: Microsoft Basic Render Driver', $hardware, $pass) |
        Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'device record' { Read-MatchedDepthPlayerEvidence $log.FullName }
    @($engine, $warp.Replace('Direct3D11', 'Direct3D12'), $pass) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'device record' { Read-MatchedDepthPlayerEvidence $log.FullName }
    @($engine, $warp, $hardware, $pass) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'device record' { Read-MatchedDepthPlayerEvidence $log.FullName }
    @($engine, $pass, $warp) | Set-Content -LiteralPath $log.FullName -Encoding ascii
    Assert-Refusal 'fixture result' { Read-MatchedDepthPlayerEvidence $log.FullName }
    'Matched depth evidence controls passed.'
} finally {
    Remove-Item -LiteralPath $log.FullName
}
