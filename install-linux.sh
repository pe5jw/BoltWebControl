#!/usr/bin/env bash
# BoltWebControl — Linux installatie
# Gebruik: ./install-linux.sh
set -euo pipefail

INSTALL_DIR="${HOME}/.local/share/BoltWebControl"
SERVICE_FILE="${HOME}/.config/systemd/user/boltwebcontrol.service"
BINARY="BoltWebControl"

echo "=== BoltWebControl Linux Installer ==="
echo

# 1. Hamlib
if ! command -v rigctld &>/dev/null; then
    echo "[1/4] rigctld niet gevonden — Hamlib installeren..."
    if command -v apt-get &>/dev/null; then
        sudo apt-get install -y libhamlib-utils
    elif command -v pacman &>/dev/null; then
        sudo pacman -S --noconfirm hamlib
    elif command -v dnf &>/dev/null; then
        sudo dnf install -y hamlib-utils
    else
        echo "FOUT: Installeer Hamlib handmatig: https://hamlib.github.io"
        exit 1
    fi
else
    echo "[1/4] rigctld gevonden: $(which rigctld)"
fi

# 2. dialout groep
if ! groups "${USER}" | grep -q dialout; then
    echo "[2/4] Gebruiker toevoegen aan 'dialout' groep..."
    sudo usermod -aG dialout "${USER}"
    echo "      HERSTART SESSION voor groepswijziging (of: newgrp dialout)"
else
    echo "[2/4] dialout groep: OK"
fi

# 3. Binary installeren
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ARCH="$(uname -m)"
if [[ "$ARCH" == "aarch64" ]]; then
    PUB_DIR="publish/linux-arm64"
else
    PUB_DIR="publish/linux-x64"
fi

if [[ -f "${SCRIPT_DIR}/${PUB_DIR}/${BINARY}" ]]; then
    echo "[3/4] Installeren vanuit ${PUB_DIR}/..."
    mkdir -p "${INSTALL_DIR}"
    cp -r "${SCRIPT_DIR}/${PUB_DIR}/." "${INSTALL_DIR}/"
    chmod +x "${INSTALL_DIR}/${BINARY}"
    EXEC_CMD="${INSTALL_DIR}/${BINARY}"
elif command -v dotnet &>/dev/null; then
    echo "[3/4] Geen publish-binary — gestart via dotnet run"
    EXEC_CMD="dotnet run --project ${SCRIPT_DIR}/src/BoltWebControl/BoltWebControl.csproj --configuration Release"
    INSTALL_DIR="${SCRIPT_DIR}"
else
    echo "FOUT: Geen binary en geen .NET SDK."
    echo "Publiceer: dotnet publish src/BoltWebControl -r linux-x64 -c Release"
    exit 1
fi

# 4. systemd service
echo "[4/4] systemd user service..."
mkdir -p "$(dirname "${SERVICE_FILE}")"
cat > "${SERVICE_FILE}" <<EOF
[Unit]
Description=BoltWebControl
After=network.target

[Service]
Type=simple
WorkingDirectory=${INSTALL_DIR}
ExecStart=${EXEC_CMD}
Restart=on-failure
RestartSec=5
Environment=ASPNETCORE_ENVIRONMENT=Production

[Install]
WantedBy=default.target
EOF

systemctl --user daemon-reload
systemctl --user enable boltwebcontrol.service

echo
echo "=== Klaar ==="
echo "Starten:   systemctl --user start boltwebcontrol"
echo "Status:    systemctl --user status boltwebcontrol"
echo "Logs:      journalctl --user -u boltwebcontrol -f"
echo "Interface: http://localhost:5090"
echo
echo "Configuratie: ${INSTALL_DIR}/appsettings.json"
echo "  SerialPort: $(ls /dev/tty{USB,ACM}* 2>/dev/null | head -1 || echo '/dev/ttyUSB0')"
