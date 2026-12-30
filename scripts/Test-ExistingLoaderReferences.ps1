<#
.SYNOPSIS
Checks direct BepInEx 5 and Harmony 2 references in a trusted UGEVR Mono build.
.DESCRIPTION
Use a clean PowerShell process, the SHA-256 of the trusted build and both loader
hashes from an independent inspection. LoaderCore contains BepInEx.dll and
0Harmony.dll. Only the pinned repository Cecil library is loaded as code.

A direct API match with differing unsigned assembly versions does not prove
runtime binding. RequireExactIdentity rejects even those version differences.
This read-only check neither inspects custom patcher behavior nor grants
permission to deploy, replace a loader or launch a player.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Injector,
    [Parameter(Mandatory)][string]$LoaderCore,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$InjectorSha256,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$BepInExSha256,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$HarmonySha256,
    [switch]$RequireExactIdentity
)

$ErrorActionPreference = 'Stop'
# From the pinned 5.4.23.5 x64 archive used by Package-V5Mono.ps1.
$vendor = Join-Path $PSScriptRoot '../vendor/BepInEx/BepInEx/core'
$cecil = (Get-Item -LiteralPath (Join-Path $vendor 'Mono.Cecil.dll')).FullName
if ((Get-FileHash -LiteralPath $cecil).Hash -ne '7AE470288FFF4A402899C254D0A76CEFEF55877F5C54F96E83C797CC5BB6E2F6') {
    throw 'Expected the pinned Mono.Cecil library.'
}
Add-Type -Path $cecil
if ([Mono.Cecil.ModuleDefinition].Assembly.Location -ne $cecil) {
    throw 'Run in a clean PowerShell process with repository Cecil.'
}

function Read-CheckedModule([string]$Path, [string]$Hash) {
    # Parse the same bytes we hashed. Never probe beside the injector or
    # execute an assembly from the candidate loader.
    $stream = [IO.MemoryStream]::new([IO.File]::ReadAllBytes((Get-Item -LiteralPath $Path).FullName), $false)
    $streams.Add($stream)
    if ((Get-FileHash -InputStream $stream).Hash -ne $Hash) {
        throw "SHA-256 mismatch for $([IO.Path]::GetFileName($Path))."
    }
    $stream.Position = 0
    $module = [Mono.Cecil.ModuleDefinition]::ReadModule($stream, $parameters)
    $modules.Add($module)
    return $module
}

function Test-DirectReference($Reference, $Module) {
    try { $definition = $Reference.Resolve() }
    catch { throw "Unresolved loader reference $($Reference.FullName): $_" }
    if (!$definition -or ![object]::ReferenceEquals($definition.Module, $Module)) {
        throw "Unresolved loader reference $($Reference.FullName)"
    }
    if ($definition -is [Mono.Cecil.TypeDefinition]) {
        if (!$definition.IsPublic -or $definition.IsValueType -ne $Reference.IsValueType) {
            throw "Incompatible loader type $($Reference.FullName)"
        }
    } else {
        # BaseUnityPlugin's constructor and Logger getter are protected.
        $protectedBase = $definition.IsFamily -and $definition.DeclaringType.FullName -ceq 'BepInEx.BaseUnityPlugin' -and
            $definition.Name -cin '.ctor','get_Logger'
        if (!$definition.IsPublic -and !$protectedBase) {
            throw "Inaccessible loader member $($Reference.FullName)"
        }
        if ($definition -is [Mono.Cecil.MethodDefinition]) {
            if ($definition.HasThis -ne $Reference.HasThis -or
                $definition.GenericParameters.Count -ne $Reference.GenericParameters.Count) {
                throw "Incompatible loader method $($Reference.FullName)"
            }
        } elseif ($definition.IsStatic) {
            # The injector uses CodeInstruction instance fields only.
            throw "Incompatible loader field $($Reference.FullName)"
        }
    }
}

$streams = [Collections.Generic.List[IO.MemoryStream]]::new()
$modules = [Collections.Generic.List[Mono.Cecil.ModuleDefinition]]::new()
$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
try {
    foreach ($directory in $resolver.GetSearchDirectories()) { $resolver.RemoveSearchDirectory($directory) }
    $parameters = [Mono.Cecil.ReaderParameters]::new()
    $parameters.AssemblyResolver = $resolver
    $payload = Read-CheckedModule $Injector $InjectorSha256
    $plugin = $payload.GetType('Injector')
    if ($payload.Assembly.Name.Name -cne 'UnityVRInjector' -or $plugin.BaseType.FullName -cne 'BepInEx.BaseUnityPlugin') {
        throw 'Expected the standard UnityVRInjector Mono plugin.'
    }
    $types = @($payload.GetTypeReferences())
    $members = @($payload.GetMemberReferences())
    $hashes = @{ BepInEx = $BepInExSha256; '0Harmony' = $HarmonySha256 }
    $pinned = @{ BepInEx = '5.4.23.5'; '0Harmony' = '2.9.0.0' }
    $results = foreach ($name in 'BepInEx','0Harmony') {
        $assembly = @( $payload.AssemblyReferences | Where-Object Name -eq $name )
        $candidate = Read-CheckedModule (Join-Path $LoaderCore "$name.dll") $hashes[$name]
        $identity = $candidate.Assembly.Name
        if ($assembly.Count -ne 1 -or $assembly[0].Name -cne $name -or $identity.Name -cne $name -or
            $identity.Version.Major -ne ([version]$pinned[$name]).Major -or
            $identity.PublicKeyToken.Length -or $assembly[0].PublicKeyToken.Length -or
            $identity.Culture -or $assembly[0].Culture) {
            throw "Unexpected loader identity for $name."
        }
        $exact = $identity.FullName -ceq $assembly[0].FullName
        if (!$exact -and ($RequireExactIdentity -or $assembly[0].Version.ToString() -ne $pinned[$name])) {
            throw "Assembly identity mismatch: requested $($assembly[0].FullName), found $($identity.FullName)."
        }
        $loaderTypes = @($types | Where-Object { $_.Scope -eq $assembly[0] })
        $loaderMembers = @($members | Where-Object { $_.DeclaringType.Scope -eq $assembly[0] })
        if (!$loaderTypes.Count -or !$loaderMembers.Count) { throw "Missing direct references to $name." }

        # Bind only these in-memory TypeRefs to the verified module. Cecil
        # resolves generic MemberRefs using their declaring type's scope.
        foreach ($type in $loaderTypes) { $type.Scope = $candidate }
        foreach ($reference in $loaderTypes + $loaderMembers) { Test-DirectReference $reference $candidate }
        [pscustomobject]@{
            Name = $name
            RequestedVersion = $assembly[0].Version.ToString()
            InstalledVersion = $identity.Version.ToString()
            ExactAssemblyIdentity = $exact
            Sha256 = $hashes[$name].ToUpperInvariant()
            TypeReferenceCount = $loaderTypes.Count
            MemberReferenceCount = $loaderMembers.Count
        }
    }
    [pscustomobject]@{
        InjectorSha256 = $InjectorSha256.ToUpperInvariant()
        DirectReferencesResolved = $true
        ExactAssemblyIdentity = ($results.ExactAssemblyIdentity -notcontains $false)
        RuntimeSupportEstablished = $false
        Assemblies = $results
    }
} finally {
    foreach ($module in $modules) { $module.Dispose() }
    foreach ($stream in $streams) { $stream.Dispose() }
    $resolver.Dispose()
}
