# OfflineAP

A Wi-Fi access point for Windows that has no internet uplink, or one that only lets through domains you approve.

OfflineAP turns the PC's Wi-Fi adapter into an access point. Connected phones and tablets get an IP address and can talk to the PC (and to each other), but they cannot reach the internet. The PC's own internet connection is never shared.

![OfflineAP main window](docs/screenshot-en.png)

## Download — build 22 (Windows x64)

- [Installer](https://github.com/umutcanozcann/OfflineAP/releases/download/v22/OfflineAP-Setup.exe) — SHA-256: `c7bf1c33bca7b7622200a64c7507db8f2bab9fdf64b0364a9bd8c9ee0ed88f5d`

The installer is a self-extracting archive that runs `setup\kur.cmd` with administrator rights. It installs to `C:\Program Files\OfflineAP` and adds Start menu and desktop shortcuts and an entry under Installed apps; `kaldir.cmd` in the install folder removes it. .NET is embedded, nothing else needs to be installed. The binaries are not code-signed, so Windows SmartScreen may show a warning. The installer screens and `BENIOKU.txt` are in Turkish only.

## Features

- **Modes**
  - *Offline*: IP forwarding stays off, the built-in DNS resolves no names and nothing is relayed.
  - *Controlled access*: each requested domain waits for your approval; ready-made presets, including one that blocks DNS-over-HTTPS and iCloud Private Relay.
- **Broadcast methods**: Hosted Network (`netsh wlan`) and Wi-Fi Direct, for newer adapters that no longer support Hosted Network (marked experimental).
- **Band choice** (2.4 / 5 GHz) on Realtek drivers that expose it.
- Built-in DHCP server (default network 192.168.50.0/24, PC at 192.168.50.1).
- Optional mDNS pass-through for AirPlay / screen mirroring, and an optional "internet available" reply to the phones' connectivity checks so they stay on the network.
- **Device list**: live download speed, optional ping-based latency, loss and link quality, last packet, totals, connection time.
  - *Experimental*: the upload speed and the "Silent" status are not reliable yet, because traffic coming from devices is not fully counted. The interface marks both with an asterisk.
- Connection log and program log.
- English and Turkish interface (**Dil / Language** menu).
- No fixed default password: on first run, and whenever a broadcast is started without one, OfflineAP asks for a password (8–63 characters) and can generate a random one.

## Requirements

- Windows 10 or 11, 64-bit.
- A Wi-Fi adapter that supports Hosted Network or Wi-Fi Direct. Check with `netsh wlan show drivers`.
- Administrator rights: the program changes `netsh`, IP and Windows Firewall settings.

## Build from source

Requires the .NET 9 SDK. Packaging the installer also needs WinRAR.

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist\app
powershell -ExecutionPolicy Bypass -File setup\paketle.ps1
```

The first command produces `dist\app\OfflineAP.exe`, which can be run directly as administrator. The second builds `dist\OfflineAP-Setup.exe`.

## License

Apache License 2.0; see [LICENSE](LICENSE). Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
