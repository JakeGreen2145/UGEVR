#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$EditorPath,[Parameter(Mandatory)][string]$BepInExArchive)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '..\..\scripts\Build-Contributor.ps1'
$editor = Get-Item -LiteralPath $EditorPath
$sourceReferences = Join-Path $editor.DirectoryName 'Data\Managed\UnityEngine'
$module = 'UnityEngine.PhysicsModule.dll'
$expected = '0C1B678CA171ACCAA7F0C9D2219F4BA073BABA2C09F0E4114AAF81C4FDD4DF6F'
$installed = Join-Path $sourceReferences $module
if ((Get-FileHash -LiteralPath $installed).Hash -ne $expected) { throw 'Installed physics reference differs from pin.' }

$tempBase = (Get-Item -LiteralPath $env:TEMP).FullName
$root = Join-Path $tempBase ('ugevr-physics-ref-' + [guid]::NewGuid().ToString('N').Substring(0,12))
$references = Join-Path $root 'editor\Data\Managed\UnityEngine'
New-Item -ItemType Directory -Path $references -Force | Out-Null
$privateEditor = Join-Path $root 'editor\Unity.exe'
Copy-Item -LiteralPath $editor.FullName -Destination $privateEditor
foreach ($name in 'UnityEngine.dll','UnityEngine.CoreModule.dll','UnityEngine.ImageConversionModule.dll','UnityEngine.UIModule.dll') {
    Copy-Item -LiteralPath (Join-Path $sourceReferences $name) -Destination $references
}

function Assert-PhysicsRefused([string]$Destination) {
    try {
        & $build -EditorPath $privateEditor -BepInExArchive $BepInExArchive -Destination $Destination
    } catch {
        if ($_.Exception.Message -ne "Missing or mismatched pinned input: $references\$module") { throw }
        if (Test-Path -LiteralPath $Destination) { throw 'Rejected input unexpectedly created build output.' }
        return
    }
    throw 'Expected physics reference refusal.'
}

Assert-PhysicsRefused (Join-Path $root 'missing')
$privateModule = Join-Path $references $module
Copy-Item -LiteralPath $installed -Destination $privateModule
[IO.File]::AppendAllText($privateModule, 'changed contributor fixture')
Assert-PhysicsRefused (Join-Path $root 'changed')
if ((Get-FileHash -LiteralPath $installed).Hash -ne $expected) { throw 'Installed physics reference changed.' }
# Only delete this run's fixture after both refusals and the installed hash check.
$fixture = Get-Item -LiteralPath $root
if ($fixture.FullName -ne $root -or $fixture.Parent.FullName -ne $tempBase -or
    $fixture.Name -cnotmatch '^ugevr-physics-ref-[a-f0-9]{12}$' -or
    ($fixture.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Unexpected physics test cleanup path.'
}
Remove-Item -LiteralPath $fixture.FullName -Recurse -Force
Write-Output 'PASS pinned physics reference, missing module refusal and modified private copy refusal.'
