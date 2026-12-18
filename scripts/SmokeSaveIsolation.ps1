# Shared by the smoke runner and explicit crash recovery, under Local\UGEVR-Smoke.
function Invoke-SmokeSaveIsolation {
    param([ValidateSet('preflight','prepare','restore')][string]$Action,
          [ValidateSet('Firewatch','OuterWilds')][string]$Game,
          [ValidatePattern('^smoke-[a-f0-9]{32}$')][string]$Run)
    if(Get-Process Firewatch,OuterWilds -ErrorAction SilentlyContinue){
        throw "Cannot $Action saves while a game is running"
    }
    if($Action -eq 'restore'){
        # An orphaned worker could still be between staging and game launch.
        $owners = Get-CimInstance Win32_Process -ErrorAction Stop | Where-Object {
            $_.ProcessId -ne $PID -and $_.Name -match '^(python[0-9.]*|UGEVR.Controller|pwsh|powershell)\.exe$' -and
            $_.CommandLine -like "*$Run*"
        }
        if($owners){throw "Smoke process still owns $Run. Leave saves isolated until it exits."}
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
