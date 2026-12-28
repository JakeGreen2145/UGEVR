param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
& "$PSScriptRoot\Invoke-Il2CppContract.ps1" @PSBoundParameters -Name TransformHierarchy -Mock Hierarchy -Sources 'RuntimeApi','TransformHierarchy'
