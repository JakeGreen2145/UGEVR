# Stage only source for a fresh cooperative project. Never start an editor.
param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$selector = [IO.File]::ReadAllText("$repo\src\AuthoringSelector.cs")
# Unity 2019's C# compiler predates nullable directives. No runtime code changes.
if ($selector -cnotmatch '\A#nullable disable\r?\n') { throw 'Review changed selector source' }
$folder = New-Item -ItemType Directory -Path $Destination
$files = @("$repo\src\AuthoringBrowser.cs","$PSScriptRoot\ProbeDial.cs","$PSScriptRoot\DialLookup.cs",
           "$PSScriptRoot\DialScenario.cs","$PSScriptRoot\ComponentProbe.cs","$PSScriptRoot\link.xml")
Copy-Item -LiteralPath $files -Destination $folder.FullName
[IO.File]::WriteAllText((Join-Path $folder.FullName 'AuthoringSelector.cs'),
    ($selector -creplace '\A#nullable disable\r?\n',''), [Text.UTF8Encoding]::new($false))
