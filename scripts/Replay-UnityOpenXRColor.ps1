param([Parameter(Mandatory)][string]$LinearReceipt,
    [Parameter(Mandatory)][string]$GammaReceipt,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ArchiveSha256)
$ErrorActionPreference = 'Stop'
$matrix = [ordered]@{}
foreach ($space in 'Linear','Gamma') {
    $path = if ($space -eq 'Linear') { $LinearReceipt } else { $GammaReceipt }
    $path = (Resolve-Path -LiteralPath $path).ProviderPath
    $receipt = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($receipt.evidence -cne 'controlled-unity-scripted-openxr-color' -or
        $receipt.space -cne $space -or $receipt.archiveSha256 -ne $ArchiveSha256 -or
        $receipt.passed -isnot [bool] -or !$receipt.passed -or @($receipt.cases).Count -ne 4) {
        throw "Invalid $space receipt or archive identity"
    }
    $directory = Split-Path $path -Parent
    foreach ($entry in $receipt.logs.PSObject.Properties) {
        if ($entry.Name -cnotmatch '^(editor\.log|distribution\.yaml|(player|injector)-(28|29|91|87)\.log)$' -or
            (Get-FileHash -LiteralPath (Join-Path $directory $entry.Name)).Hash -ne $entry.Value) {
            throw "Invalid $space log hash for $($entry.Name)"
        }
    }
    $matrix[$space] = @(foreach ($offer in 28,29,91,87) {
        $cases = @($receipt.cases | Where-Object { $_.offer -eq $offer })
        $name = "player-$offer.log"
        if ($cases.Count -ne 1 -or $cases[0].space -cne $space -or
            $cases[0].exitCode -isnot [int] -or !$receipt.logs.PSObject.Properties[$name]) {
            throw "Invalid $space case $offer"
        }
        $case = & "$PSScriptRoot\Read-UnityOpenXRColor.ps1" -Log (Join-Path $directory $name) `
            -ExitCode $cases[0].exitCode -ColorSpace $space -Offer $offer
        if (!$case.passed) { throw "$space case $offer failed replay. $($case.failure)" }
        $case
    })
}
$matrix
