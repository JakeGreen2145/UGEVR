@echo off
setlocal
pushd "%~dp0..\..\.." || exit /b 1
if not exist build\DeviceExample mkdir build\DeviceExample
pushd build\DeviceExample || exit /b 1
set "flags=/nologo /W4 /WX /O2 /I..\..\sdk\include /UNDEBUG"
cl %flags% /TC /c ..\..\sdk\examples\device\client.c || goto fail
cl %flags% /std:c++17 /EHs /I..\..\sdk\host ..\..\sdk\host\PosePublisher.cpp ..\..\sdk\examples\device\host.cpp client.obj /Fe:device.exe || goto fail
.\device.exe || goto fail
popd
popd
exit /b 0
:fail
popd
popd
exit /b 1
