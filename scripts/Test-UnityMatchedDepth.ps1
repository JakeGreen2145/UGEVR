param(
    [Parameter(Mandatory)][string]$ExpectedCommit,
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..").ProviderPath
$actual = git -C $repo rev-parse HEAD
if ($LASTEXITCODE -or $ExpectedCommit -cne $actual) { throw 'Check out the reviewed full commit SHA' }
$changes = git -C $repo status --porcelain
if ($LASTEXITCODE -or $changes) { throw 'Use a clean reviewed worktree' }
$Editor = (Resolve-Path -LiteralPath $Editor).ProviderPath
$id = 'matched-depth-' + [guid]::NewGuid().ToString('N')
$project = Join-Path $repo "build\$id"
$logs = Join-Path $repo "evidence\$id"
New-Item -ItemType Directory -Force -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings",$logs | Out-Null
'{"dependencies":{"com.unity.modules.physics":"1.0.0"}}' | Set-Content -Encoding ascii "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ascii "$project\ProjectSettings\ProjectVersion.txt"
$fixture = "$repo\diagnostics\UnityMatchedDepth"
Copy-Item -LiteralPath "$fixture\BuildDepthFixture.cs" -Destination "$project\Assets\Editor"
$assets = @("$fixture\DepthFixture.cs", "$fixture\DepthFixtureEffect.cs", "$fixture\DepthChart.shader",
    "$fixture\MatchedDepth.shader", "$fixture\MatchedDepth.cs", "$fixture\BuiltInMatchedDepth.cs")
Copy-Item -LiteralPath $assets -Destination "$project\Assets"

function Invoke-FixtureProcess($file, $options, $log, $seconds) {
    $arguments = $options + @('-logFile', ('"' + $log + '"'))
    $process = Start-Process -FilePath $file -ArgumentList $arguments -WorkingDirectory $project -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit($seconds * 1000)) {
            $process.Kill()
            if (!$process.WaitForExit(10000)) { throw "Could not verify process shutdown. See $log" }
            throw "Fixture process timed out. See $log"
        }
        if ($process.ExitCode -ne 0) { throw "Fixture process exited $($process.ExitCode). See $log" }
    } finally { $process.Dispose() }
}

Invoke-FixtureProcess $Editor @('-batchmode','-nographics','-quit','-projectPath',('"' + $project + '"'),
    '-executeMethod','BuildDepthFixture.Build') "$logs\editor.log" 240
$player = "$project\Player\MatchedDepth.exe"
Invoke-FixtureProcess $player @('-batchmode','-force-d3d11','-force-driver-type-warp') "$logs\player.log" 60
if (-not (Select-String -LiteralPath "$logs\player.log" -Quiet -Pattern 'Microsoft Basic Render Driver')) {
    throw "CPU WARP device was not verified. See $logs\player.log"
}
$marker = '^MATCHED_DEPTH_PASS pairs=3 resize=1 stale=3 failureRetry=1 effects=7$'
if (@(Select-String -LiteralPath "$logs\player.log" -Pattern $marker).Count -ne 1 -or
    (Select-String -LiteralPath "$logs\player.log" -Quiet -Pattern '^MATCHED_DEPTH_FAIL|^Shader error')) {
    throw "Missing or invalid fixture result. See $logs\player.log"
}
[ordered]@{
    commit = $actual
    playerSha256 = (Get-FileHash -LiteralPath $player).Hash
    graphics = 'D3D11 WARP'
    unity = '2019.4.31f1'
    result = 'PASS'
} | ConvertTo-Json | Set-Content -Encoding ascii "$logs\result.json"
Get-Content -LiteralPath "$logs\result.json"
