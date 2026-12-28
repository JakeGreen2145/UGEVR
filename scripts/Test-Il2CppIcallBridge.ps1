param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion, [switch]$SkipManaged)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name IcallBridge -Sources IcallBridge
