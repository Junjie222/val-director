@echo off
setlocal
set "MVM_PROFILE_GPU_VIEWMODEL=1"
set "MVM_PROFILE_TIMER_INTERVAL_MS=16"
set "MVM_EXE=%~dp0Valorant-MVM-Cosmetic-Reconstruction-Experimental.exe"
if not exist "%MVM_EXE%" (
  echo The local VALORANT MVM executable is missing from this folder.
  exit /b 1
)
if "%~1"=="" (
  start "" /D "%~dp0" "%MVM_EXE%" --reconstruct
  exit /b 0
)
if /I "%~x1"==".vrf" (
  start "" /D "%~dp0" "%MVM_EXE%" --reconstruct "%~f1"
  exit /b 0
)
start "" /wait /D "%~dp0" "%MVM_EXE%" %*
exit /b %ERRORLEVEL%
