function Read-MatchedDepthUnityIdentity([string]$Log) {
    $records = @(Select-String -LiteralPath $Log -CaseSensitive -Pattern '^Initialize engine version:')
    if ($records.Count -ne 1 -or
        $records[0].Line -cnotmatch '^Initialize engine version: (?<version>2019\.4\.31f1) \((?<revision>bd5abf232a62)\)\s*$') {
        throw "Expected one Unity 2019.4.31f1 (bd5abf232a62) engine record in $Log"
    }
    [ordered]@{ version = $Matches.version; revision = $Matches.revision }
}

function Read-OpenXRDepthShader([string]$Log, [ValidateSet('editor','player')][string]$Stage) {
    $records = @(Select-String -LiteralPath $Log -CaseSensitive -Pattern '^OPENXR_PROBE_DEPTH_SHADER\b')
    $pattern = '^OPENXR_PROBE_DEPTH_SHADER stage=' + $Stage +
        ' api=Direct3D11 shader=Unlit/Color passes=(?<passes>[1-9][0-9]{0,3}) renderer=(?<renderer>\S.*?)[ ]*$'
    if ($records.Count -ne 1 -or $records[0].Line -cnotmatch $pattern) {
        throw "Expected one supported D3D11 Unlit/Color pass record for $Stage in $Log"
    }
    $renderer = $Matches.renderer
    $passes = [int]$Matches.passes
    if ($Stage -eq 'player' -and $renderer -cne 'Microsoft Basic Render Driver') {
        throw "Expected a WARP player shader record in $Log"
    }
    [ordered]@{renderer=$renderer; passes=$passes}
}

function Read-MatchedDepthPlayerEvidence([string]$Log) {
    $engine = Read-MatchedDepthUnityIdentity $Log
    $records = @(Select-String -LiteralPath $Log -CaseSensitive -Pattern '^MATCHED_DEPTH_DEVICE\b')
    if ($records.Count -ne 1 -or
        $records[0].Line -cnotmatch '^MATCHED_DEPTH_DEVICE api=(?<api>Direct3D11) vendor=(?<vendor>1414) device=(?<device>008c) renderer=(?<renderer>Microsoft Basic Render Driver)[ ]*$') {
        throw "Expected one selected D3D11 WARP device record in $Log"
    }
    $device = [ordered]@{
        api = $Matches.api
        vendorId = $Matches.vendor
        deviceId = $Matches.device
        renderer = $Matches.renderer
    }
    $marker = '^MATCHED_DEPTH_PASS pairs=3 resize=1 stale=3 failureRetry=1 effects=7[ ]*$'
    $pass = @(Select-String -LiteralPath $Log -CaseSensitive -Pattern '^MATCHED_DEPTH_PASS\b')
    if ($pass.Count -ne 1 -or $pass[0].Line -cnotmatch $marker -or
        $pass[0].LineNumber -le $records[0].LineNumber -or
        (Select-String -LiteralPath $Log -Quiet -Pattern '^MATCHED_DEPTH_FAIL|^Shader error')) {
        throw "Missing or invalid fixture result in $Log"
    }
    [ordered]@{ engine = $engine; device = $device }
}
