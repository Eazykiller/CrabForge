#!/bin/sh
# CrabForge updater for source checkouts on Linux (counterpart of update.cmd).
set -eu
cd "$(dirname "$0")"

echo "CrabForge Updater"
echo "-----------------"

echo "[1/3] Closing running CrabForge instances..."
pkill -x RageForge.Gui 2>/dev/null || true
sleep 1

echo "[2/3] Pulling latest changes from Git..."
git pull --ff-only

echo "[3/3] Building Release..."
dotnet build RageForge.slnx -c Release

echo "Done. Starting CrabForge..."
nohup ./src/RageForge.Gui/bin/Release/net10.0/RageForge.Gui >/dev/null 2>&1 &
