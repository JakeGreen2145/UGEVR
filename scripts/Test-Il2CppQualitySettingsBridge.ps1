param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name QualitySettingsBridge -Mock Quality -Sources 'RuntimeApi','QualitySettingsBridge' -PassMockPaths
