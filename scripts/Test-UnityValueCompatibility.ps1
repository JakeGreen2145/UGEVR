# Run after building the injector against newer Unity references. A fixture
# compiled only against Unity 2017 cannot reproduce these MemberRef failures.
param([string]$Injector = "$PSScriptRoot/../src/bin/Release/net35/UnityVRInjector.dll")

$ErrorActionPreference = 'Stop'
Add-Type -Path "$PSScriptRoot/../vendor/BepInEx/BepInEx/core/Mono.Cecil.dll"
$module = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $Injector).Path)
try {
    if ($module.Assembly.Name.Name -ne 'UnityVRInjector') { throw 'Expected UnityVRInjector.dll' }
    $unsupported = foreach ($member in $module.GetMemberReferences()) {
        if ($member.Name -ne 'Equals' -or $member.Parameters.Count -ne 1) { continue }
        $owner = $member.DeclaringType.FullName
        if ($owner -match '^UnityEngine\.(Vector3|Vector4|Matrix4x4|Rect|Quaternion|Color)$' -and
            $member.Parameters[0].ParameterType.FullName -eq $owner) {
            $member.FullName
        }
    }
    if ($unsupported) {
        throw "Unity 2017 lacks typed equality overloads. Use UnityValue.Same for these calls. $unsupported"
    }
    $modern = $module.GetMemberReferences() | Where-Object {
        ($_.DeclaringType.FullName -eq 'UnityEngine.Renderer' -and $_.Name -in 'get_forceRenderingOff','set_forceRenderingOff') -or
        ($_.DeclaringType.FullName -eq 'UnityEngine.Rendering.GraphicsSettings' -and $_.Name -eq 'get_currentRenderPipeline') -or
        ($_.DeclaringType.FullName -eq 'UnityEngine.CanvasGroup' -and $_.Name -eq 'get_isActiveAndEnabled')
    }
    if ($modern) { throw "Direct references to unavailable Unity 2017 APIs: $($modern.FullName)" }
    Write-Output 'Unity 2017 equality and rendering reference checks passed.'
} finally {
    $module.Dispose()
}
