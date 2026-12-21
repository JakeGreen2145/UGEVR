# Shared by the smoke runner and explicit crash recovery, under Local\UGEVR-Smoke.
function Assert-SmokeDisposableProfile {
    param([ValidateSet('Firewatch','OuterWilds')][string]$Game,
          [string]$Approval, [string]$ApprovalSha256)

    if (!$Approval -or $ApprovalSha256 -cnotmatch '\A[a-f0-9]{64}\z') {
        throw 'An independently pinned disposable profile approval is required'
    }
    $action = if ($Game -eq 'Firewatch') {'firewatch-disposable-preflight'} else {'outer-wilds-disposable-preflight'}
    $raw = & python -B "$PSScriptRoot/../diagnostics/smoke_saves.py" $action $Approval $ApprovalSha256
    if ($LASTEXITCODE -or !$raw) { throw 'Disposable profile preflight refused' }
    $receipt = $raw | ConvertFrom-Json
    if ($receipt.verified -ne $true -or $receipt.scope -cne 'profile-and-staged-seed-only' -or
        $receipt.approvalSha256 -cne $ApprovalSha256) {
        throw 'Invalid disposable profile preflight receipt'
    }
}

function Invoke-SmokeSaveIsolation {
    param([ValidateSet('preflight','prepare','restore')][string]$Action,
          [ValidateSet('Firewatch','OuterWilds')][string]$Game,
          [ValidatePattern('^smoke-[a-f0-9]{32}$')][string]$Run)
    if(Get-Process Firewatch,OuterWilds -ErrorAction SilentlyContinue){
        throw "Cannot $Action saves while a game is running"
    }
    if($Action -eq 'restore'){
        $proofRaw = & python -B "$PSScriptRoot/../diagnostics/smoke_saves.py" restore-proof $Game $Run
        if($LASTEXITCODE -or !$proofRaw){throw "Save restore proof refused for $Run"}
        $proof = $proofRaw | ConvertFrom-Json
        if($null -eq $proof.processId -or $proof.processId -lt 0){throw "Invalid save restore proof for $Run"}
        # Check after verifying the receipt and just before the restore operation.
        $processes = @(Get-CimInstance Win32_Process -ErrorAction Stop)
        if ($PID -notin $processes.ProcessId) { throw "Save restore process scope is unavailable for $Run" }
        $owners = $processes | Where-Object {
            $_.ProcessId -ne $PID -and (
                ($proof.processId -gt 0 -and $_.ProcessId -eq $proof.processId) -or
                $_.Name -match '^(Firewatch|OuterWilds)\.exe$' -or
                ($_.Name -match '^(python[0-9.]*|UGEVR.Controller|pwsh|powershell)\.exe$' -and
                 (!$_.CommandLine -or $_.CommandLine -like "*$Run*")))
        }
        if($owners){throw "Save restore process scope is occupied or uncertain for $Run"}
    }
    $raw = & python -B "$PSScriptRoot/../diagnostics/smoke_saves.py" $Action $Game $Run
    if($LASTEXITCODE -or !$raw){throw "Save $Action failed for $Run. $raw"}
    $receipt = $raw | ConvertFrom-Json
    if(($Action -eq 'preflight' -and $receipt.verified -ne $true) -or
       ($Action -ne 'preflight' -and $receipt.run -ne $Run) -or
       ($Action -eq 'prepare' -and $receipt.isolated -ne $true) -or
       ($Action -eq 'restore' -and ($receipt.restored -ne $true -or !$receipt.saveHashes))){
        throw "Invalid save $Action receipt"
    }
    return $receipt
}
