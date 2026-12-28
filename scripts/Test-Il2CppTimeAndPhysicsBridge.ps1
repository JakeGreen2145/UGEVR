param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name TimeAndPhysicsBridge -Mock Time -Sources 'RuntimeApi','TimeAndPhysicsBridge' -PassMockPaths
