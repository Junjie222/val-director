@echo off
setlocal
rem Starts the newest verified VALORANT Movie Maker package (private local build).
rem Optional argument: the bundled .vrf, a .mvmcine project or a .mvmshot.json camera take.
set "MVM_PACKAGE=C:\Users\USER\Documents\Codex\2026-10-13\task-5\VALORANT-MVM-Cinematic-Handoff-20261019-StudioPolish-r1"
if not exist "%MVM_PACKAGE%\Start VALORANT Movie Maker.cmd" (
  echo VALORANT Movie Maker package not found:
  echo %MVM_PACKAGE%
  pause
  exit /b 1
)
call "%MVM_PACKAGE%\Start VALORANT Movie Maker (path-traced export).cmd" %*
exit /b %ERRORLEVEL%
