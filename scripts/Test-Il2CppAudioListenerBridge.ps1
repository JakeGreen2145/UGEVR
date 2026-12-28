param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name AudioListenerBridge -Mock AudioListener -Sources 'RuntimeApi','AudioListenerBridge' -PassMockPaths
