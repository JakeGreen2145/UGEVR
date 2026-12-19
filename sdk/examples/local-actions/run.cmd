@echo off
setlocal
pushd "%~dp0..\..\.." || exit /b 1
if not exist build\LocalActionSdk mkdir build\LocalActionSdk
pushd build\LocalActionSdk || exit /b 1
set "example=..\..\sdk\examples\local-actions"
cl /nologo /W4 /WX /O2 /std:c++17 /EHs /LD /I..\..\sdk\include /I..\..\sdk\host ..\..\sdk\host\ActionPublisher.cpp "%example%\host.cpp" /Fe:LocalActions.dll || goto fail
set "PATH=%CD%;%PATH%"
set "Platform=AnyCPU"
dotnet restore "%example%" --source . -p:NuGetAudit=false || goto fail
dotnet build "%example%" -c Release --no-restore || goto fail
"%example%\bin\Release\net35\LocalExample.exe" || goto fail
dotnet "%example%\bin\Release\net10.0\LocalExample.dll" || goto fail
popd
popd
exit /b 0
:fail
popd
popd
exit /b 1
