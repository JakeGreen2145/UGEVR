param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name UniversalNativeInputCoordinator `
    -Sources 'NativeXInputFallback', 'NativeRawInputFallback', 'NativeUnityInputFallback', 'UniversalNativeInputCoordinator'
