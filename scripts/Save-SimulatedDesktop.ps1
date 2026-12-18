param(
    [Parameter(Mandatory)][string]$SessionDirectory,
    [Parameter(Mandatory)][ValidateSet('active','disabled','resumed','walk','pause','unpause','timed')][string]$Checkpoint
)
# Capture only the owned Unity player client area. Never sample the desktop,
# which can include other windows even when the game is the foreground app.
$ErrorActionPreference = 'Stop'
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$config = Get-Item -LiteralPath $env:VR_CONFIG_PATH
$repo = Split-Path $PSScriptRoot -Parent
if ($config.Name -ne 'config' -or $config.Parent.Parent.FullName -ne (Join-Path $repo 'evidence') -or
    !(Get-Content -LiteralPath (Join-Path $config.FullName 'steamvr.vrsettings') -Raw | ConvertFrom-Json).driver_unityvrtest.enable) {
    throw 'Expected isolated simulator settings.'
}
# The supervisor and injector replace their snapshots during gameplay.
# Retry only sharing/lock violations, never a failed ownership or state check.
function Read-SessionSnapshot([string]$Path) {
    for ($attempt = 0; ; $attempt++) {
        try { return [IO.File]::ReadAllText($Path) }
        catch [System.IO.IOException] {
            if ($attempt -ge 5 -or ($_.Exception.GetBaseException().HResult -band 0xffff) -notin 32,33) { throw }
            Start-Sleep -Milliseconds 40
        }
    }
}
$record = Read-SessionSnapshot "$session/session.yaml"
if ($record -notmatch '(?m)^state: "active"\s*$' -or $record -notmatch '(?m)^owned_process: "true"\s*$' -or
    $record -notmatch '(?m)^process_id: "([0-9]+)"\s*$') { throw 'Expected an active owned session.' }
$game = Get-Process -Id $Matches[1]
if ($game.ProcessName -notin 'OuterWilds','Firewatch' -or
    $record -notmatch '(?m)^process_start_utc_ticks: "([0-9]+)"\s*$' -or
    $game.StartTime.ToUniversalTime().Ticks -ne [long]$Matches[1]) { throw 'Unexpected process identity.' }
$path = Join-Path $session "desktop-$Checkpoint.png"
if (Test-Path -LiteralPath $path) { throw 'Existing window evidence.' }
if (!('UgevrWindowSample' -as [type])) {
    Add-Type -AssemblyName System.Drawing
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class UgevrWindowSample {
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    public static int[] Size(IntPtr window, uint expected) {
        Rect rect;
        uint pid;
        var name = new StringBuilder(256);
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0 || pid != expected ||
            GetClassName(window, name, name.Capacity) == 0 || name.ToString() != "UnityWndClass" ||
            !GetClientRect(window, out rect) || rect.right <= 0 || rect.bottom <= 0 ||
            rect.right > 8192 || rect.bottom > 8192 || (long)rect.right * rect.bottom > 33554432)
            throw new InvalidOperationException("Expected the test game's Unity window.");
        return new int[] { rect.right, rect.bottom };
    }
    public static void Capture(IntPtr window, uint expected, IntPtr dc, int width, int height) {
        var size = Size(window, expected);
        if (size[0] != width || size[1] != height) throw new InvalidOperationException("Window resized.");
        uint pid;
        if (!PrintWindow(window, dc, 3)) throw new InvalidOperationException("Window read failed.");
        if (GetWindowThreadProcessId(window, out pid) == 0 || pid != expected)
            throw new InvalidOperationException("Window owner changed.");
    }
}
'@
}
if ($record -notmatch '(?m)^run_id: "([a-f0-9-]+)"\s*$') { throw 'Missing run ID.' }
$runId = $Matches[1]
$until = (Get-Date).AddSeconds(8)
do {
    $status = Read-SessionSnapshot "$session/injector-status.yaml"
    $render = if ($Checkpoint -eq 'disabled') { 'false' } else { 'true' }
    $inputState = if ($Checkpoint -eq 'disabled') { 'disabled' } else { 'active' }
    if ($status -match "(?m)^run_id: '$runId'\s*$" -and
        $status -match "(?m)^process_id: $($game.Id)\s*$" -and
        $status -match "(?m)^rendering_active: $render\s*$" -and
        $status -match "(?m)^gameplay_input_state: '$inputState'\s*$") {
        $previous = [UgevrWindowSample]::SetThreadDpiAwarenessContext([IntPtr](-4))
        if ($previous -eq [IntPtr]::Zero) { throw 'Cannot determine physical window resolution.' }
        try {
            $size = [UgevrWindowSample]::Size($game.MainWindowHandle, $game.Id)
            $image = [Drawing.Bitmap]::new($size[0], $size[1], [Drawing.Imaging.PixelFormat]::Format24bppRgb)
            try {
                $graphics = [Drawing.Graphics]::FromImage($image)
                try {
                    $dc = $graphics.GetHdc()
                    try { [UgevrWindowSample]::Capture($game.MainWindowHandle, $game.Id, $dc, $size[0], $size[1]) }
                    finally { $graphics.ReleaseHdc($dc) }
                } finally { $graphics.Dispose() }
                if ($game.HasExited) { throw 'Game exited during window capture.' }
                $file = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
                try { $image.Save($file, [Drawing.Imaging.ImageFormat]::Png) }
                finally { $file.Dispose() }
            } finally { $image.Dispose() }
        } finally { [void][UgevrWindowSample]::SetThreadDpiAwarenessContext($previous) }
        $status | Set-Content -LiteralPath "$session/desktop-$Checkpoint.yaml" -Encoding utf8
        return
    }
    Start-Sleep -Milliseconds 200
} while ((Get-Date) -lt $until -and !$game.HasExited)
throw "Did not observe the expected game state at $Checkpoint."
