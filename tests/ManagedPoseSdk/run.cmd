@echo off
setlocal
pushd "%~dp0..\.." || exit /b 1
if not exist build\ManagedPoseSdk mkdir build\ManagedPoseSdk
pushd build\ManagedPoseSdk || exit /b 1
cl /nologo /W4 /WX /O2 /std:c++17 /EHs /LD /I..\..\sdk\include /I..\..\sdk\host ..\..\sdk\host\PosePublisher.cpp ..\..\tests\ManagedPoseSdk\host.cpp /Fe:ControlledPose.dll || goto fail
set "PATH=%CD%;%PATH%"
set "test=..\..\tests\ManagedPoseSdk"
dotnet restore "%test%" --source . -p:NuGetAudit=false || goto fail
dotnet build "%test%" -c Release --no-restore || goto fail
"%test%\bin\Release\net35\ManagedPoseSdk.exe" || goto fail
dotnet "%test%\bin\Release\net10.0\ManagedPoseSdk.dll" || goto fail
popd
popd
exit /b 0
:fail
popd
popd
exit /b 1
