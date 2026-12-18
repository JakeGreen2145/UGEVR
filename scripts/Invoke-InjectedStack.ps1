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
$started=$false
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
    . "$PSScriptRoot/Use-IsolatedTestHeadset.ps1" -CantedEyes -StartMonitorWithSlowShutdown *> "$logs/start.log"
    $started=$true
    $options=@()
    if($HighDefinition){$options+='--high-definition'} elseif($UniversalOverlay){$options+='--universal-overlay'} elseif($Universal){$options+='--universal'}
    & python -B -m diagnostics.injected_stack $Run $Package @options *> "$logs/worker.log"
    if($LASTEXITCODE){throw "Stack worker failed. See $logs/worker.log"}
} finally {
    try {
        if($started){
            if(Get-Process Stack,OuterWilds,Firewatch -ErrorAction SilentlyContinue){throw 'Preserving runtime while player is active'}
            $stop=& "$PSScriptRoot/Stop-IsolatedTestHeadset.ps1" -ServerTimeoutSeconds 110
            if(!$stop.GracefulExit){throw 'Runtime shutdown incomplete'}
            $stop | ConvertTo-Json | Set-Content "$logs/shutdown.json"
        }
    } finally {
        if($owned){$lock.ReleaseMutex()}
        $lock.Dispose()
        Pop-Location
    }
}
