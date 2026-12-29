param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion,
    [ValidateSet('x64','x86')][string]$Architecture = 'x64')
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name RenderTextureBridge -Mock RenderTexture -Sources 'RuntimeApi','RenderTextureBridge'
