@echo off
setlocal
pushd "%~dp0..\..\.." || exit /b 1
if not exist build\PoseFeedback mkdir build\PoseFeedback
pushd build\PoseFeedback || exit /b 1
set "example=..\..\sdk\examples\pose-feedback"
cl /nologo /W4 /WX /O2 /std:c++17 /EHs /LD /I..\..\sdk\include /I..\..\sdk\host ..\..\sdk\host\PosePublisher.cpp ..\..\src\OpenVrPoseHost.cpp /Fe:UGEVR.OpenXR.dll || goto fail
set "PATH=%CD%;%PATH%"
set "Platform=AnyCPU"
dotnet restore "%example%" --source . -p:NuGetAudit=false || goto fail
dotnet build "%example%" -c Release --no-restore || goto fail
"%example%\bin\Release\net35\FeedbackExample.exe" || goto fail
dotnet "%example%\bin\Release\net10.0\FeedbackExample.dll" || goto fail
popd
popd
exit /b 0
:fail
popd
popd
exit /b 1
