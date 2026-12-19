param([Parameter(Mandatory)][string]$Controller,[Parameter(Mandatory)][string]$Stage)
$ErrorActionPreference = 'Stop'
$digest = (Get-FileHash -LiteralPath $Controller).Hash
$null = New-Item -ItemType Directory -Path $Stage
Copy-Item -LiteralPath "$PSScriptRoot\Bindings\Program.cs","$PSScriptRoot\Bindings\Selection.csproj" -Destination $Stage
& dotnet build "$Stage\Selection.csproj" -c Release "-p:ControllerPath=$Controller" -v:q | Out-Host
if ($LASTEXITCODE) { throw 'Cannot build the private selection fixture against this controller.' }
$result = @(& dotnet "$Stage\bin\Release\net10.0\Selection.dll" "$Stage\profiles" $digest)
if ($LASTEXITCODE -or $result.Count -ne 1 -or $result[0] -cne '-ugevrActionBindings=v1/steam:1001/5/a') {
    throw 'Invalid per-game selection, fallback or peer isolation.'
}
$result[0]
