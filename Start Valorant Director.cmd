@echo off
rem Starts Valorant Director. If Microsoft's .NET 10 Desktop Runtime is missing, offers to download and install it first.
setlocal
title Valorant Director
set "APP=%~dp0Valorant-Director.exe"
if not exist "%APP%" (
  echo  Valorant-Director.exe is not next to this file. Unzip the whole folder first.
  pause
  exit /b 1
)
rem A download that brings its own .NET needs nothing else.
if exist "%~dp0coreclr.dll" goto launch
call :runtime
if not errorlevel 1 goto launch
echo.
echo  Valorant Director needs Microsoft's free .NET 10 Desktop Runtime,
echo  which is not installed on this PC yet.
echo.
echo    1  Download and install it now  (about 60 MB, from Microsoft)
echo    2  Open Microsoft's download page instead
echo    3  Cancel
echo.
choice /c 123 /n /m "  Press 1, 2 or 3: "
if errorlevel 3 exit /b 1
if errorlevel 2 goto page
set "SETUP=%TEMP%\windowsdesktop-runtime-10-win-x64.exe"
echo.
echo  Downloading from Microsoft...
curl.exe -L --fail --silent --show-error -o "%SETUP%" "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe"
if errorlevel 1 (
  echo  The download did not finish.
  goto page
)
rem Run the installer only when Windows confirms that Microsoft signed it.
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s=Get-AuthenticodeSignature -LiteralPath $env:SETUP; if($s.Status -eq 'Valid' -and $s.SignerCertificate.Subject -like '*O=Microsoft Corporation*'){exit 0}else{exit 1}"
if errorlevel 1 (
  echo  The downloaded file is not signed by Microsoft, so it was not run.
  del "%SETUP%" 2>nul
  goto page
)
echo  Installing. Windows may ask for permission.
"%SETUP%" /install /passive /norestart
del "%SETUP%" 2>nul
call :runtime
if not errorlevel 1 goto launch
echo  The runtime was not found after the install.
:page
start "" "https://dotnet.microsoft.com/download/dotnet/10.0"
echo.
echo  On that page, under ".NET Desktop Runtime", choose the x64 installer.
echo  Install it, then open this file again.
pause
exit /b 1
:launch
start "" /D "%~dp0" "%APP%" %*
exit /b 0
:runtime
for /d %%D in ("%ProgramFiles%\dotnet\shared\Microsoft.WindowsDesktop.App\10.*") do exit /b 0
if defined DOTNET_ROOT for /d %%D in ("%DOTNET_ROOT%\shared\Microsoft.WindowsDesktop.App\10.*") do exit /b 0
exit /b 1
