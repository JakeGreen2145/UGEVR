# Offline fixture. Use a standard release injector compiled with repository dependencies.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Injector)

$ErrorActionPreference = 'Stop'
$check = Join-Path $PSScriptRoot '../scripts/Test-ExistingLoaderReferences.ps1'
$vendor = Join-Path $PSScriptRoot '../vendor/BepInEx/BepInEx/core'
$inputs = @{
    Injector = $Injector
    InjectorSha256 = (Get-FileHash -LiteralPath $Injector).Hash
    LoaderCore = $vendor
    BepInExSha256 = '8255B28902886085C578B9E427D3073C97002DB85176D2090CDEDA90EF14CE70'
    HarmonySha256 = '1A21CC03424FC82C3DD1346905D16494536B9595AE4162228D99FB7C285C1031'
}
function Assert-LoaderRefusal([string]$Reason) {
    try { $null = & $check @inputs -RequireExactIdentity }
    catch {
        if ($_.Exception.Message -notlike "*$Reason*") { throw }
        return
    }
    throw "Expected refusal for $Reason."
}

$baseline = & $check @inputs -RequireExactIdentity
if (!$baseline.ExactAssemblyIdentity -or !$baseline.DirectReferencesResolved -or
    $baseline.Assemblies.Count -ne 2 -or $baseline.RuntimeSupportEstablished) {
    throw 'Pinned product loader references failed.'
}

# Change only temporary copies of pinned product assemblies, never a player's loader.
$temp = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'ugevr-loader-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $temp
try {
    $inputs.LoaderCore = $temp
    Copy-Item -LiteralPath "$vendor/BepInEx.dll" -Destination $temp
    $path = Join-Path $temp '0Harmony.dll'
    $fixture = [Mono.Cecil.ModuleDefinition]::ReadModule("$vendor/0Harmony.dll")
    try {
        $original = $fixture.Assembly.Name.Version
        $fixture.Assembly.Name.Version = [version]'2.8.0.0'
        $fixture.Write($path)
        Assert-LoaderRefusal 'SHA-256 mismatch'
        $inputs.HarmonySha256 = (Get-FileHash -LiteralPath $path).Hash
        Assert-LoaderRefusal 'Assembly identity mismatch'
        $report = & $check @inputs
        if (!$report.DirectReferencesResolved -or $report.ExactAssemblyIdentity -or
            $report.Assemblies[1].ExactAssemblyIdentity -or $report.RuntimeSupportEstablished) {
            throw 'Version difference should remain visible in API-only mode.'
        }

        # Compile with the staged version and check the emitted AssemblyRef.
        # The ordinary build must retain its pinned dependency.
        $project = Join-Path $PSScriptRoot '../src/UnityVRInjector.csproj'
        $output = Join-Path $temp 'artifacts'
        dotnet build $project -c Release --artifacts-path $output "-p:ExistingLoaderReferences=$temp" --nologo -v:q
        if ($LASTEXITCODE) { throw 'Existing loader reference build failed.' }
        $exact = $inputs.Clone()
        $exact.Injector = Join-Path $output 'bin/UnityVRInjector/release/UnityVRInjector.dll'
        $exact.InjectorSha256 = (Get-FileHash -LiteralPath $exact.Injector).Hash
        $result = & $check @exact -RequireExactIdentity
        if (!$result.ExactAssemblyIdentity -or $result.Assemblies[1].RequestedVersion -ne '2.8.0.0') {
            throw 'Reference build did not target the staged Harmony identity.'
        }
        Assert-LoaderRefusal 'Assembly identity mismatch'

        $fixture.Assembly.Name.Version = $original
        $method = $fixture.GetType('HarmonyLib.Harmony').Methods | Where-Object Name -eq 'UnpatchSelf'
        $method.IsPrivate = $true
        $fixture.Write($path)
        $inputs.HarmonySha256 = (Get-FileHash -LiteralPath $path).Hash
        Assert-LoaderRefusal 'Inaccessible loader member'
        $method.Name = 'MissingInFixture'
        $fixture.Write($path)
        $inputs.HarmonySha256 = (Get-FileHash -LiteralPath $path).Hash
        Assert-LoaderRefusal 'Unresolved loader reference'
    } finally { $fixture.Dispose() }
} finally {
    Remove-Item -LiteralPath "$temp/BepInEx.dll", "$temp/0Harmony.dll" -Force -ErrorAction SilentlyContinue
    $artifacts = Join-Path $temp 'artifacts'
    if (Test-Path -LiteralPath $artifacts) {
        $folder = Get-Item -LiteralPath $artifacts
        if ($folder.Parent.FullName -ne (Get-Item -LiteralPath $temp).FullName -or
            $folder.Name -cne 'artifacts' -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected test output directory.'
        }
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
    Remove-Item -LiteralPath $temp -Force
}
'Existing loader reference checks passed.'
