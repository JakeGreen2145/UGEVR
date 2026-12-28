# Action sets share eye-gaze sampling. Both packaged input hosts also
# expose the same native controller ABI and fallback devices.
param([switch]$NativeInput)
$src = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$units = 'OpenXREyeGaze', 'OpenXRActions'
if ($NativeInput) {
    $units += 'UniversalNativeInputCoordinator', 'UniversalNativeInputAbi',
        'NativeXInputFallback', 'NativeRawInputFallback', 'NativeUnityInputFallback'
}
foreach ($unit in $units) { Join-Path $src "$unit.cpp" }
