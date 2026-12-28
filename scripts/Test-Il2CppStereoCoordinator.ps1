param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name StereoCoordinator -Mock StereoCoordinator -Sources 'RuntimeApi','CameraDiscovery','TransformHierarchy','IcallBridge','StereoCoordinator'
