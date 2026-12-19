@echo off
setlocal
pushd "%~dp0..\.." || exit /b 1
if not exist build\PoseSdk mkdir build\PoseSdk
pushd build\PoseSdk || exit /b 1
set "flags=/nologo /W4 /WX /O2 /I..\..\sdk\include /UNDEBUG"
cl %flags% /TC /c ..\..\tests\PoseSdk\client.c || goto fail
cl %flags% /std:c++17 /EHs /I..\..\sdk\host ..\..\sdk\host\PosePublisher.cpp ..\..\tests\PoseSdk\main.cpp client.obj /Fe:pose_test.exe || goto fail
.\pose_test.exe || goto fail
popd
popd
exit /b 0
:fail
popd
popd
exit /b 1
