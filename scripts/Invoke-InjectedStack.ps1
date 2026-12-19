# Internal child of Test-UnityCameraStack. Keep OpenVR overrides process-local.
param(
    [Parameter(Mandatory)][ValidatePattern('^unity-stack-[a-f0-9]{32}$')][string]$Run,
    [Parameter(Mandatory)][string]$Package,
    [switch]$Universal,
    [switch]$UniversalOverlay,
    [switch]$HighDefinition
)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$logs=Join-Path $repo "evidence\$Run"
$env:PATH="$repo\.local-tools\pwsh;$env:PATH"
$lock=New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$owned=$false
$clientAttempted=$false
$workerCompleted=$false
$admissionHash=""
$inventory=Join-Path $PSScriptRoot "SmokeDriverInventory.ps1"
Push-Location $repo
try {
    try { $owned=$lock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned=$true }
    if(!$owned -or (Get-Process Stack,Firewatch,OuterWilds,vrmonitor,vrserver,vrcompositor -ErrorAction SilentlyContinue)){
        throw 'Another scenario, player or SteamVR runtime is active.'
    }
    $raw=(Get-Content -LiteralPath "$env:LOCALAPPDATA\UGEVR\raw-bmp-root.txt" -Raw).Trim()
    if(!$raw.StartsWith('X:\UGEVR\') -or !(Test-Path -LiteralPath $raw) -or (Get-PSDrive X).Free -lt 4GB){
        throw 'External capture storage unavailable or low.'
    }
    if(!(Test-Path -LiteralPath "$repo\build\$Run\Player\Stack.exe") -or (Test-Path "$logs\session")){
        throw 'Expected a fresh disposable stack player.'
    }
    foreach ($file in "start.log","refusal-shutdown.json","shutdown.json","result.json","stack-completed-inventory.json","steamvr-inventory.json") {
        if (Test-Path -LiteralPath (Join-Path $logs $file)) { throw "Stack evidence directory has prior run records." }
    }
    $options=@()
    if($HighDefinition){$options+='--high-definition'} elseif($UniversalOverlay){$options+='--universal-overlay'} elseif($Universal){$options+='--universal'}
    $admissionHash=& "$PSScriptRoot/Start-VerifiedStackRuntime.ps1" -RunDirectory $logs
    $clientAttempted=$true
    & python -B -m diagnostics.injected_stack $Run $Package --admission-hash $admissionHash @options *> "$logs/worker.log"
    if($LASTEXITCODE){throw "Stack worker failed. See $logs/worker.log"}
    $workerCompleted=$true
} finally {
    try {
        if($clientAttempted){
            if(Get-Process Stack,OuterWilds,Firewatch -ErrorAction SilentlyContinue){throw 'Preserving runtime while player is active'}
            $stop=& "$PSScriptRoot/Stop-VerifiedStackRuntime.ps1" -RunDirectory $logs -AdmissionHash $admissionHash
            if(!$stop.GracefulExit){throw 'Runtime shutdown incomplete'}
            $stop | ConvertTo-Json | Set-Content -Encoding UTF8 "$logs/shutdown.json"
            if ($workerCompleted) {
                $completed=& $inventory -RunDirectory $logs -Headset canted -Phase Complete -ExpectedHash $admissionHash
                $completed | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 "$logs/stack-completed-inventory.json"
                & python -B -m diagnostics.stack_inventory_producer $Run
                if ($LASTEXITCODE) { throw "Completed stack inventory could not be bound to the player." }
            }
        }
    } finally {
        if($owned){$lock.ReleaseMutex()}
        $lock.Dispose()
        Pop-Location
    }
}
