param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name EyeTexturePool -Mock EyeTexturePool -Sources 'RuntimeApi','RenderTextureBridge','EyeTexturePool'
