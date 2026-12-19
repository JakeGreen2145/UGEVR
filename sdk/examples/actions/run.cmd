@echo off
setlocal
pushd "%~dp0..\..\.." || exit /b 1
if not exist build\ActionSdk mkdir build\ActionSdk
pushd build\ActionSdk || exit /b 1
set "flags=/nologo /W4 /WX /O2 /I..\..\sdk\include /UNDEBUG"
set "example=..\..\sdk\examples\actions"
cl %flags% /TC /c "%example%\client.c" || goto fail
set "cpp=%flags% /std:c++17 /EHs /I..\..\sdk\host"
cl %cpp% ..\..\sdk\host\ActionPublisher.cpp "%example%\native.cpp" client.obj /Fe:actions.exe || goto fail
.\actions.exe || goto fail
cl %cpp% /LD ActionPublisher.obj "%example%\host.cpp" /Fe:ControlledActions.dll || goto fail
set "PATH=%CD%;%PATH%"
set "Platform=AnyCPU"
dotnet restore "%example%" --source . -p:NuGetAudit=false || goto fail
dotnet build "%example%" -c Release --no-restore || goto fail
"%example%\bin\Release\net35\ActionExample.exe" || goto fail
dotnet "%example%\bin\Release\net10.0\ActionExample.dll" || goto fail
popd
popd
exit /b 0
:fail
popd
popd
exit /b 1
