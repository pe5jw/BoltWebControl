# BoltWebControl

Self-hosted web CAT control — ASP.NET Core server, bediening via browser.  
Werkt op **Windows, Linux en macOS**. Ideaal voor remote gebruik via BoltTunnel.

## Projecten

| Project | Omschrijving |
|---------|--------------|
| `BoltCat.Core` | Gedeelde rigctld TCP client + rig state model |
| `BoltWebControl` | ASP.NET Core webserver + SignalR + frontend (cross-platform) |
| `BoltWebControl.App` | WinForms tray wrapper (Windows-only) |
| `BoltAudioBridge` | WebRTC ↔ soundcard audio bridge (in ontwikkeling) |

---

## Snel starten

### Linux / macOS

**Vereisten:**
- [.NET 10 SDK](https://dot.net)
- Hamlib: `sudo apt install libhamlib-utils` (Debian/Ubuntu)
- Seriële poort: `sudo usermod -aG dialout $USER` (daarna opnieuw inloggen)

```bash
git clone https://github.com/pe5jw/BoltWebControl
cd BoltWebControl
dotnet run --project src/BoltWebControl
```

Of installeren als systemd service:
```bash
chmod +x install-linux.sh
./install-linux.sh
```

Pas `src/BoltWebControl/appsettings.json` aan:
```json
{
  "Rigctld": {
    "Rig": "1043",
    "SerialPort": "/dev/ttyUSB0",
    "BaudRate": 9600
  }
}
```

Zoek modelnummer: `rigctld -l | grep -i yaesu`

---

### Windows (tray app)

```powershell
dotnet run --project src\BoltWebControl.App
```

### Windows (console)

```powershell
dotnet run --project src\BoltWebControl
```

---

## Publiceren (self-contained binary)

```bash
# Linux x64
dotnet publish src/BoltWebControl -r linux-x64 -c Release /p:PublishProfile=linux-x64

# Linux ARM64 (Raspberry Pi 64-bit)
dotnet publish src/BoltWebControl -r linux-arm64 -c Release /p:PublishProfile=linux-arm64

# Windows x64
dotnet publish src/BoltWebControl -r win-x64 -c Release /p:PublishProfile=win-x64
```

Binary staat in `publish/<platform>/BoltWebControl[.exe]`.

---

## Configuratie

Volgorde (later overschrijft eerder):
1. `appsettings.json` — basis defaults
2. `appsettings.Linux.json` / `appsettings.Windows.json` — platform defaults  
3. Omgevingsvariabelen: `Rigctld__Rig=1043 Rigctld__SerialPort=/dev/ttyUSB0`

Seriële poorten:
- Windows: `COM3`, `COM7`
- Linux: `/dev/ttyUSB0`, `/dev/ttyACM0`
- macOS: `/dev/cu.usbserial-XXXX`

---

## Via BoltTunnel

Luistert op `0.0.0.0:5090` — bereikbaar via BoltTunnel zonder extra configuratie.

---

## Stack

- ASP.NET Core .NET 10 — cross-platform
- SignalR — realtime state push
- Hamlib rigctld — CAT backend
- Vanilla JS frontend
- SIPSorcery + Hexa.NET.MiniAudio — audio (in ontwikkeling)

## Licentie

MIT — PE5JW Joeri
