param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name RenderTextureBridge -Mock RenderTexture -Sources 'RuntimeApi','RenderTextureBridge'
