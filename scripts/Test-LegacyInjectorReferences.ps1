[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Injector,
    [Parameter(Mandatory)][string]$GameManaged
)

$ErrorActionPreference = 'Stop'
$injectorFile = Get-Item -LiteralPath $Injector
$managed = Get-Item -LiteralPath $GameManaged
if ($injectorFile.PSIsContainer -or -not $managed.PSIsContainer) {
    throw 'Supply an injector file and a managed assembly directory.'
}
$enginePath = Join-Path $managed.FullName 'UnityEngine.dll'
if (Test-Path -LiteralPath (Join-Path $managed.FullName 'UnityEngine.CoreModule.dll')) {
    throw 'Expected monolithic UnityEngine.dll references.'
}
$engineHash = (Get-FileHash -LiteralPath $enginePath -Algorithm SHA256).Hash

Add-Type -Path (Join-Path $PSScriptRoot '../vendor/BepInEx/BepInEx/core/Mono.Cecil.dll')

function Test-UnityType($Type) {
    $Type = $Type.GetElementType()
    while ($null -ne $Type.DeclaringType) { $Type = $Type.DeclaringType }
    return ($Type.Namespace -ceq 'UnityEngine' -or $Type.Namespace.StartsWith('UnityEngine.', [StringComparison]::Ordinal) -or
            $Type.Scope.Name -eq 'UnityEngine' -or $Type.Scope.Name -like 'UnityEngine.*')
}

$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
$module = $null
try {
    foreach ($directory in $resolver.GetSearchDirectories()) { $resolver.RemoveSearchDirectory($directory) }
    $resolver.AddSearchDirectory($managed.FullName)
    $parameters = [Mono.Cecil.ReaderParameters]::new()
    $parameters.AssemblyResolver = $resolver
    $module = [Mono.Cecil.ModuleDefinition]::ReadModule($injectorFile.FullName, $parameters)
    if ($module.Assembly.Name.Name -cne 'UnityVRInjector.V5' -or
        $module.AssemblyReferences.Name -contains 'UnityEngine.CoreModule') {
        throw 'Expected a UnityVRInjector.V5 assembly referencing the monolithic engine.'
    }
    $descriptions = @($module.Assembly.CustomAttributes | Where-Object {
        $_.AttributeType.FullName -ceq 'System.Reflection.AssemblyDescriptionAttribute'
    })
    if ($descriptions.Count -ne 1 -or $descriptions[0].ConstructorArguments.Count -ne 1 -or
        $descriptions[0].ConstructorArguments[0].Value -cne "UGEVR.Experimental.UnityEngine.SHA256=$engineHash") {
        throw 'The injector is not bound to the supplied UnityEngine.dll hash.'
    }

    $types = @($module.GetTypeReferences() | Where-Object { Test-UnityType $_ })
    $members = @($module.GetMemberReferences() | Where-Object { Test-UnityType $_.DeclaringType })
    foreach ($reference in $types + $members) {
        $definition = $reference.Resolve()
        if ($null -eq $definition -or [IO.Path]::GetDirectoryName($definition.Module.FileName) -ne $managed.FullName) {
            throw "Unresolved Unity reference in supplied assemblies: $($reference.FullName)"
        }
    }

    $required = @(
        'System.Void UnityEngine.Camera::Render()'
        'System.IntPtr UnityEngine.Texture::GetNativeTexturePtr()'
        'System.Void UnityEngine.GL::IssuePluginEvent(System.Int32)'
    )
    foreach ($signature in $required) {
        if ($members.FullName -cnotcontains $signature) { throw "Missing required reference: $signature" }
    }
    if ($members.FullName -ccontains 'System.Void UnityEngine.GL::IssuePluginEvent(System.IntPtr,System.Int32)') {
        throw 'The experimental bridge requires the legacy integer GL event overload.'
    }

    [pscustomobject]@{
        EngineSha256 = $engineHash
        TypeReferenceCount = $types.Count
        MemberReferenceCount = $members.Count
    }
}
finally {
    if ($null -ne $module) { $module.Dispose() }
    $resolver.Dispose()
}
