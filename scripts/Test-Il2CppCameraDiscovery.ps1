param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name CameraDiscovery -Mock CameraStack -Sources 'RuntimeApi','CameraDiscovery'
