# NEXLINK (PhoneBridge — Demo / In Progress)

> **Status:** Active Demo — currently in active development.

<p align="center">
  <img src="docs/phonebridge-demo.jpg" alt="PhoneBridge Command Center Demo" width="760" />
</p>

**NEXLINK** is a native, local-first, cryptographically authenticated connectivity ecosystem bridging **Android smartphones (Android 7.0 – Android 15+)** and **Windows 10/11 PCs**.

Engineered with **.NET 10 (C# 14, WPF + WinRT Contracts)** on Windows and **Native Kotlin + Jetpack Compose** on Android, NEXLINK operates directly over your local network, USB ADB tunnel, and Bluetooth without cloud relays, mandatory accounts, or manufacturer lock-in.

---

## Core Capabilities

| Capability | Highlights |
| :--- | :--- |
| **Cryptographic Device Pairing** | Instant QR-code single-use token pairing, 6-digit Short Authentication String (SAS) verification, UDP LAN auto-discovery (`:45990`), Mutual TLS 1.3 (`:45991`), ECDSA P-256 certificate pinning, DPAPI/Keystore key protection, multi-device switching, and one-click access revocation. |
| **Notification Center** | Real-time Android notification mirroring, app icons, search & app filtering, inline `RemoteInput` quick replies (WhatsApp, Signal, Telegram, Messages, Slack), bidirectional dismissal sync, synthesized desktop notification chimes, per-app muting, and Privacy Mask mode. |
| **Cellular Phone Calls** | Real-time incoming/active call detection, Caller ID & contact lookup, floating incoming-call overlay window, outgoing dialpad, contact quick-dial, call control (`InCallService` / Notification Action / `TelecomManager`), and honest 3-tier Bluetooth Hands-Free Profile (HFP) two-way PC audio routing & diagnostics. |
| **SMS & Contacts** | Full SMS conversation history, unread indicators, multipart SMS sending (`SmsManager`), real-time incoming SMS push, and searchable synced Android contacts. |
| **File Explorer & High-Speed Transfers** | Browse Android storage (`Download`, `DCIM`, `Pictures`, `Documents`, `Music`, `Movies`), drag-and-drop files or folders (`Smart File Drop`), dedicated TLS 1.3 binary transfer socket (`:45992`), 128 KB pooled streaming chunks, pause & byte-offset `.nexpart` resume, duplicate detection, and full `SHA-256` integrity verification. |
| **Photo & Media Gallery** | On-demand JPEG thumbnail streaming (never downloads your entire phone gallery), photo/video filtering, full-screen lightbox viewer, copy image to clipboard, HD download, and direct drag-out into Windows applications. |
| **Smart Clipboard** | Real-time Windows-to-Android text/image clipboard sync, Android-to-Windows sync via Foreground Focus, Quick Settings Tile, Persistent Notification Action, and System Share Sheet, plus searchable pinned Clipboard History. |
| **Advanced Device Control & Media** | Live battery/temperature/charging telemetry, storage & network indicators, Ring My Phone (alarm stream), Do Not Disturb toggle, active `MediaSession` playback controls, Bluetooth A2DP PC Speaker Sink (`AudioPlaybackConnection`), remote URL opener, and Android app launcher. |
| **Phone Screen Mirroring** | Integrated `scrcpy` + `adb` studio supporting USB Debugging and Android 11+ Wireless Debugging (`adb pair` / `adb connect`), adjustable resolution/bitrate/FPS, full-screen mode, MP4 screen recording, and lossless PNG screenshot capture. |
| **6-Theme Customization Engine** | Six distinct built-in themes (**NEXLINK DARK**, **GAMING**, **BUSINESS**, **MINIMAL**, **LIGHT**, **AMOLED**) with live accent color swatches, custom hex overrides, adjustable surface corner radius (`0–20px`), Comfortable/Compact density, sidebar styles, Device Profiles, Focus Mode, Universal Search, and user-defined Automation Rules. |

---

## Repository Structure

```text
PhoneBridge/
├── dist/
│   ├── windows/
│   │   ├── NexLinkSetup-1.0.0-win-x64.exe     # Self-contained Windows GUI Installer
│   │   └── publish/                           # Standalone Windows x64 Release build
│   └── android/
│       ├── nexlink-companion-release.apk      # Installable Android Companion APK (API 24–35)
│       └── nexlink-companion-debug.apk        # Debug APK build
├── windows/
│   ├── NexLink.slnx                           # .NET 10 Solution
│   ├── src/
│   │   ├── NexLink.Core/                      # Domain models, Protocol v1.0, Crypto, Automation, Search
│   │   ├── NexLink.Data/                      # SQLite WAL persistence + DPAPI storage
│   │   ├── NexLink.Transport/                 # Mutual TLS 1.3, UDP Discovery, Chunked Transfers, WinRT BT, ADB/scrcpy
│   │   └── NexLink.Windows/                   # Native WPF Desktop App, 6-Theme Engine, MVVM ViewModels, 11 Views
│   ├── installer/                             # Native Setup Wizard project & Inno Setup script
│   └── tests/
│       └── NexLink.Tests/                     # Unit & End-to-End TLS/SQLite/Transfer/MVVM Integration Tests
├── android/
│   └── app/src/main/java/com/nexlink/companion/
│       ├── MainActivity.kt                    # Jetpack Compose UI & Offline CameraX+ZXing QR Scanner
│       ├── compatibility/                     # Android 7–15 API & Manufacturer (OEM) compatibility layer
│       ├── data/                              # Local SQLite store for trusted PCs & app rules
│       ├── features/                          # SMS, Contacts, Gallery, Storage, Ring/DND/Volume handlers
│       ├── network/                           # Mutual TLS 1.3 engine, UDP discovery, binary file streamer
│       ├── protocol/                          # Length-prefixed JSON wire protocol
│       ├── security/                          # ECDSA P-256 X.509v3 certificate & SAS HMAC engine
│       └── service/                           # ConnectedDevice Foreground Service, NotificationListener, InCall, QS Tile
├── docs/
│   ├── ARCHITECTURE.md                        # System architecture & platform API analysis
│   ├── PROTOCOL.md                            # Wire framing & Mutual TLS 1.3 security specification
│   ├── COMPATIBILITY_MATRIX.md                # Android 7–15 & OEM compatibility matrix
│   ├── SETUP_GUIDE.md                         # Step-by-step installation & pairing guide
│   └── TROUBLESHOOTING.md                     # Network, OEM battery, Bluetooth HFP, and ADB troubleshooting
└── DEVELOPMENT_STATUS.md                      # Engineering phase status, test logs & known OS constraints
```

---

## Quick Start

1. **Install on Windows:** Run `dist/windows/NexLinkSetup-1.0.0-win-x64.exe` (or run `dist/windows/publish/NexLink.exe` directly).
2. **Install on Android:** Transfer `dist/android/nexlink-companion-release.apk` to your Android 7.0+ smartphone and install it.
3. **Grant Permissions:** Open **NEXLINK** on Android -> **Permissions** tab -> enable Notification Bridge, Battery Unrestricted mode, and optional Calls/SMS/Contacts/Gallery permissions (see [SETUP_GUIDE.md](docs/SETUP_GUIDE.md) for Android 13+ sideloaded Restricted Settings notes).
4. **Pair Instantly:** Scan the QR code shown on NEXLINK Windows (or connect via Local Wi-Fi Discovery or USB Tunnel).

---

## Building from Source

### Windows (.NET 10 SDK)
```powershell
cd windows
dotnet test NexLink.slnx
dotnet publish src/NexLink.Windows/NexLink.Windows.csproj -c Release -r win-x64 --self-contained true
```

### Android (JDK 17 + Android SDK 34 + Gradle 8.7)
```powershell
cd android
gradle testDebugUnitTest assembleRelease
```

---

## Documentation Index
- [System Architecture](docs/ARCHITECTURE.md)
- [Security & Wire Protocol](docs/PROTOCOL.md)
- [Android & OEM Compatibility Matrix](docs/COMPATIBILITY_MATRIX.md)
- [Setup & Pairing Guide](docs/SETUP_GUIDE.md)
- [Troubleshooting Guide](docs/TROUBLESHOOTING.md)
- [Development Status Log](DEVELOPMENT_STATUS.md)
