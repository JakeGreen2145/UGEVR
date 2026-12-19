@echo off
setlocal
pushd "%~dp0..\..\.." || exit /b 1
if not exist build\DialEvents mkdir build\DialEvents
pushd build\DialEvents || exit /b 1
set "example=..\..\sdk\examples\dial-events"
cl /nologo /std:c++17 /EHs /O2 /W4 /WX /I..\..\sdk\include /LD "%example%\native.cpp" /Fe:DialExtension.dll || goto fail
set "Platform=AnyCPU"
dotnet restore "%example%" --source . -p:NuGetAudit=false || goto fail
dotnet build "%example%" -c Release --no-restore || goto fail
copy /y DialExtension.dll "%example%\bin\Release\net10.0\" >nul || goto fail
dotnet "%example%\bin\Release\net10.0\DialEvents.dll" || goto fail
popd
popd
exit /b 0
:fail
popd
popd
exit /b 1
