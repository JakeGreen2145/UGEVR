function Read-MatchedDepthUnityIdentity([string]$Log) {
    $records = @(Select-String -LiteralPath $Log -CaseSensitive -Pattern '^Initialize engine version:')
    if ($records.Count -ne 1 -or
        $records[0].Line -cnotmatch '^Initialize engine version: (?<version>2019\.4\.31f1) \((?<revision>bd5abf232a62)\)\s*$') {
        throw "Expected one Unity 2019.4.31f1 (bd5abf232a62) engine record in $Log"
    }
    [ordered]@{ version = $Matches.version; revision = $Matches.revision }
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
