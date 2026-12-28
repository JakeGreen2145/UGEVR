param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name StereoRuntimeHost -Mock Stereo -Sources 'RuntimeApi','RenderTextureBridge','EyeTexturePool','CameraDiscovery','TransformHierarchy','IcallBridge','StereoCoordinator','StereoRuntimeHost'
