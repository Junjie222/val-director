#!/bin/sh
# Stage canonical source into the mirror and build it (Release, offline, no restore).
set -e
P="C:/Users/USER/Documents/Codex/2026-10-13/task-5/native-vfx-pass-20261019"
"$LOCALAPPDATA/Programs/Python/Python312/python.exe" -B "$P/prepare-build.py"
cd "$P/build/desktop" && dotnet build ValorantMvm.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false -v:q -nologo 2>&1 | grep -E " error |Warn|Elapsed" | sort -u | head -40
