param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name DepthTextureDiscovery -Mock Depth -Sources 'RuntimeApi','DepthTextureDiscovery' -PassMockPaths
