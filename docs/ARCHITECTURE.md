# NEXLINK — System Architecture Specification

## 1. Executive Summary

**NEXLINK** is a production-grade, local-first cross-device connectivity ecosystem bridging **Android smartphones (Android 7.0 Nougat through Android 15+)** and **Windows 10/11 PCs**.

Unlike cloud-relayed solutions or manufacturer-locked utilities, NEXLINK operates directly over **Local Wi-Fi / LAN**, **USB (ADB Tunnel)**, and **Bluetooth (RFCOMM + Windows Audio/HFP)** using **Mutual TLS 1.3 with ECDSA P-256 pinned device certificates**, zero mandatory cloud accounts, and an explicit multi-version hardware/OS capability negotiation model.

---

## 2. Technology Stack & Framework Justification

### 2.1 Windows Desktop Ecosystem (`windows/`)
- **Runtime & Language:** `.NET 10` (`net10.0-windows10.0.26100.0`), C# 14, Nullable Reference Types enabled.
- **UI Framework:** **WPF on .NET 10 with Windows 10/11 WinRT SDK Contracts (`net10.0-windows10.0.26100.0`)** + Custom `WindowChrome` borderless shell.
  - **Architectural Justification over WinUI 3:**
    1. **True Live Dynamic Theming Engine:** NEXLINK requires 6 distinct visual themes (`NEXLINK DARK`, `GAMING`, `BUSINESS`, `MINIMAL`, `LIGHT`, `AMOLED`) plus real-time runtime mutation of accent colors, surface palettes, `CornerRadius` tokens, density (`Compact` vs `Comfortable`), sidebar styles, and animation intensity. WPF's `DynamicResource` engine re-evaluates brushes, thicknesses, corner radii, and control templates across all live visual trees instantaneously without requiring window recreation or hitting WinUI 3's `ThemeResource` runtime mutation bugs.
    2. **Deterministic CLI & Non-ASCII Path Support:** WinUI 3 relies on a legacy `.NET Framework 4.7.2` `XamlCompiler.exe` task that fails (`MSB3073`) when building from paths containing Unicode/Arabic characters (such as `d:\مشاريع جامده جدا\PhoneBridge`). WPF on `.NET 10` compiles deterministically via `dotnet build`, `dotnet test`, and `dotnet publish` across all locales and directory paths.
    3. **Full WinRT Hardware Access:** By targeting `net10.0-windows10.0.26100.0`, the application has direct, native access to `Windows.Devices.Bluetooth`, `Windows.Devices.Bluetooth.Rfcomm`, `Windows.Devices.Enumeration`, and `Windows.Media.Audio.AudioPlaybackConnection`.
- **Architecture Pattern:** Strict **MVVM** (`CommunityToolkit.Mvvm`) + Constructor **Dependency Injection** (`Microsoft.Extensions.DependencyInjection`).
- **Database:** `Microsoft.Data.Sqlite` with WAL mode enabled, parameterized queries, schema versioning, and Windows **DPAPI (`ProtectedData`)** encryption for sensitive local cryptographic keys and session secrets.

### 2.2 Android Companion Application (`android/`)
- **Language & Minimum Targets:** 100% Native **Kotlin**, `minSdk = 24` (Android 7.0), `targetSdk = 34` (Android 14), `compileSdk = 34`.
- **UI Framework:** **Jetpack Compose (Material 3)** customized with NEXLINK's signature Dark/AMOLED design tokens and custom SVG vector iconography.
- **Persistence:** **Room / SQLite** for trusted PC certificates, notification rules, and transfer logs, paired with **Android Keystore** (`EC` P-256 hardware-backed keys where supported) for identity keys.
- **Background Execution:**
  - `NexLinkNotificationListenerService` (`NotificationListenerService`) — System-bound event-driven listener for notifications, `RemoteInput` quick replies, dismissal sync, and `MediaSessionManager` active media sessions.
  - `NexLinkConnectionService` (`Service` with `foregroundServiceType="connectedDevice"`) — Compliant with Android 14/15 foreground service rules, dynamically verifying runtime prerequisites (`BLUETOOTH_CONNECT` or declared network state permissions) before invoking `ServiceCompat.startForeground`.
  - `NexLinkInCallService` (`InCallService`) & `CallStateMonitor` — Multi-tier call state detection and call control.
  - `NexLinkClipboardTileService` (`TileService`) — Quick Settings tile allowing one-tap foreground clipboard push on Android 10+ where background clipboard polling is restricted by AOSP.

---

## 3. Modular Layer Architecture

```mermaid
flowchart TD
    subgraph Windows["NEXLINK Windows Desktop (.NET 10)"]
        WUI["NexLink.Windows (WPF Views, Theme Engine, Custom Controls, Overlays)"]
        WVM["ViewModels (MVVM State, Commands, Navigation)"]
        WCORE["NexLink.Core (Domain Services, Security, Search, Profiles, Automation)"]
        WDATA["NexLink.Data (SQLite WAL Repositories + DPAPI Key Store)"]
        WTRANS["NexLink.Transport (Multi-Transport Orchestrator)"]
        WLAD["UDP LAN Discovery (:45990)"]
        WTLS["Mutual TLS 1.3 Control & Stream (:45991 / :45992)"]
        WBT["WinRT Bluetooth RFCOMM & AudioPlaybackConnection"]
        WADB["ADB Tunnel & scrcpy Mirroring Controller"]
    end

    subgraph Android["NEXLINK Android Companion (Kotlin + Compose)"]
        AUI["Compose UI (Onboarding, QR Scanner, Dashboard, Permissions)"]
        ASVC["NexLinkConnectionService (ConnectedDevice FGS)"]
        ANLS["NotificationListenerService + MediaSession Controller"]
        ACALL["CallStateMonitor + InCallService + Telecom Integration"]
        AFEAT["Feature Handlers (SMS, Contacts, Files, Gallery, DeviceControl)"]
        ACOMPAT["AndroidCompatibilityLayer (API 24..35 + OEM Guidance)"]
        ATRANS["Android Multi-Transport Engine (TLS 1.3, UDP, RFCOMM, USB)"]
    end

    WUI --> WVM --> WCORE
    WCORE --> WDATA
    WCORE --> WTRANS
    WTRANS --> WLAD & WTLS & WBT & WADB

    AUI --> ASVC
    ASVC --> ANLS & ACALL & AFEAT & ACOMPAT & ATRANS

    WLAD <-->|"UDP Multicast/Broadcast"| ATRANS
    WTLS <-->|"TLS 1.3 + ECDSA Pinning (Wi-Fi / ADB USB)"| ATRANS
    WBT <-->|"RFCOMM + HFP/A2DP"| ATRANS
    WADB <-->|"USB / Wireless ADB"| ATRANS
```

---

## 4. Capability-Aware Transport Routing

NEXLINK does **not** force all traffic through a single bottleneck. Each capability selects its optimal transport automatically:

| Capability | Primary Transport | Fallback Transport | Audio / Media Plane |
| :--- | :--- | :--- | :--- |
| **Discovery & Presence** | UDP Multicast `239.255.77.88:45990` + Broadcast | USB `adb forward` probe / Bluetooth Paired Enumeration | N/A |
| **Pairing & Auth** | Mutual TLS 1.3 over LAN (`:45991`) via QR or 6-digit SAS Code | TLS 1.3 over USB (`127.0.0.1:45991`) or Bluetooth RFCOMM | N/A |
| **Notifications, SMS, Contacts, Clipboard, Device Telemetry** | Multiplexed TLS 1.3 Persistent Control Channel (`:45991`) | USB ADB Forwarded TLS (`:45991`) -> Bluetooth RFCOMM | N/A |
| **Large File Transfer & Gallery Streaming** | Dedicated TLS 1.3 Binary Transfer Stream (`:45992`) with 128 KB chunks & byte-offset resume | USB ADB Forwarded Binary Stream (`:45992`) | N/A |
| **Phone Calls (Signaling vs Voice)** | Signaling over TLS 1.3 / RFCOMM | Notification Call Action Fallback | **Bluetooth Classic HFP (Hands-Free Profile)** managed via Windows Core Audio + Bluetooth pairing |
| **PC Media Speaker Mode** | Control via TLS 1.3 (`MediaSession`) | Bluetooth AVRCP | **Bluetooth A2DP Sink** (`AudioPlaybackConnection`) |
| **Screen Mirroring** | USB Debugging (`adb` + `scrcpy`) | Android 11+ Wireless Debugging (`adb pair` / `adb connect` + `scrcpy`) | H.264/H.265 low-latency hardware stream |

---

## 5. Honest Investigation of Platform APIs & Technical Limitations

### 5.1 Phone Calls & Two-Way Audio (Windows + Android)
1. **Call Signaling & Detection (Android):**
   - `TelephonyManager` / `TelephonyCallback` (API 31+) / `PhoneStateListener` (API 24–30) with `READ_PHONE_STATE` detects ringing, off-hook, and idle states reliably across Android 7–15.
   - `READ_CALL_LOG` + `READ_CONTACTS` provides caller phone number, display name, and contact photo on incoming calls (note: on Android 9+, `READ_CALL_LOG` in addition to `READ_PHONE_STATE` is mandatory to receive the incoming phone number string!).
2. **Call Control (Answer / Reject / End / Dial):**
   - **Dialing:** `Intent(Intent.ACTION_CALL, Uri.parse("tel:..."))` with `CALL_PHONE` places outgoing calls immediately; falls back to `Intent.ACTION_DIAL` if `CALL_PHONE` is denied.
   - **Answering:** `TelecomManager.acceptRingingCall()` works on Android 8.0+ (`API 26+`) with `ANSWER_PHONE_CALLS` on many AOSP/OEM builds, AND NEXLINK additionally inspects the active incoming-call `StatusBarNotification` inside `NotificationListenerService` to invoke its `PendingIntent` Answer/Decline actions (which works even for OEM dialers and VoIP apps like WhatsApp/Telegram!).
   - **Ending / Rejecting:** `TelecomManager.endCall()` was deprecated and restricted in Android 10+ to the Default Dialer or bound `InCallService` role unless answered/rejected via notification action `PendingIntent`. NEXLINK implements **all three mechanisms** (`InCallService` role when granted, notification action `PendingIntent` extraction, and `TelecomManager` APIs on supported SDKs) and reports exact per-call capability flags (`CanAnswer`, `CanReject`, `CanEnd`, `CanMute`, `AudioRouteMode`) to the Windows UI.
3. **Two-Way Call Audio (PC Microphone & Speakers):**
   - Public WinRT `AudioPlaybackConnection` supports **A2DP (unidirectional media sink)** only; Windows does **not** expose a user-mode C# API to synthesize raw Bluetooth SCO/HFP packets without kernel drivers.
   - **Legitimate Production Solution:** Windows 10 (2004+) and Windows 11 include native Bluetooth HFP (Hands-Free) class drivers (`BthHfa.sys`) when the phone and PC are paired over Bluetooth Classic. NEXLINK's `BluetoothCallAudioService` inspects Windows Bluetooth pairing state, HFP audio endpoints (`Windows.Devices.Enumeration` audio render/capture endpoints matching the paired phone), and `AudioPlaybackConnection` state, guiding the user to pair Bluetooth once for native OS-level two-way HFP voice routing, and clearly distinguishing:
     - **Tier 1:** Call Notification & Caller ID
     - **Tier 2:** Remote Call Control (Dial / Answer / Decline)
     - **Tier 3:** Two-Way PC Call Audio (Active Bluetooth HFP link verified)

### 5.2 Android 10+ Background Clipboard Restrictions
- Starting in Android 10 (API 29), background apps cannot silently read `ClipboardManager`.
- **Legitimate Solutions Implemented in NEXLINK:**
  - **Windows -> Android:** Works seamlessly in real time (NEXLINK Connection Service writes incoming clipboard payloads upon authorized sync).
  - **Android -> Windows:**
    1. Automatic sync whenever NEXLINK Companion enters foreground focus (`onWindowFocusChanged`).
    2. One-tap **"Send Clipboard"** action button on the persistent `NexLinkConnectionService` notification.
    3. Android `TileService` (**"NEXLINK Send Clipboard"** Quick Settings tile) that opens a zero-flicker translucent foreground trampoline activity, reads the clipboard with full OS permission, transmits it encrypted to Windows, and closes in `<80ms`.
    4. System Share Sheet target (`Intent.ACTION_SEND` for `text/plain` and `image/*`) so users can share text or images from any Android app directly to Windows clipboard or file drop!

### 5.3 Android SMS / MMS Restrictions
- Direct SMS reading (`Telephony.Sms`) and sending (`SmsManager`) require runtime `READ_SMS` and `SEND_SMS` permissions.
- On Android 13/14+, sideloaded APKs have "Restricted Settings" locked by default until the user enables **"Allow restricted settings"** in App Info. NEXLINK's Android Onboarding Wizard detects API 33+ sideload restrictions and provides direct deep-links and step-by-step instructions, while also bridging SMS/messaging replies via `NotificationListenerService` `RemoteInput` even if full SMS database permissions are not granted!

### 5.4 OEM Background Process Killers
- Xiaomi (MIUI/HyperOS), Samsung (One UI), OPPO/Realme/OnePlus (ColorOS/OxygenOS), and Huawei (EMUI) aggressively kill background sockets.
- NEXLINK mitigates this through:
  1. Binding `NotificationListenerService` + `CompanionDeviceManager` association where supported + Android 14-compliant `connectedDevice` Foreground Service.
  2. `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` flow with explicit user consent.
  3. Manufacturer-aware OEM setup cards inside the Android app that detect `Build.MANUFACTURER` and open the exact OEM Autostart / Battery screen.
  4. Fast exponential-backoff reconnection + stateless delta resynchronization (`lastSyncTimestamp`) on both Windows and Android so brief socket drops recover silently within 1–2 seconds.

---

## 6. Risk Register & Mitigations

| Risk | Severity | Mitigation |
| :--- | :--- | :--- |
| MITM / Rogue PC on public Wi-Fi | Critical | Mutual TLS 1.3 + ECDSA P-256 X.509 certificate pinning + HKDF-derived 6-digit SAS / QR public-key fingerprint verification; unauthenticated packets rejected prior to session establishment. |
| Malicious filename path traversal during file transfer | High | Strict basename extraction (`Path.GetFileName`), invalid path char stripping, root directory containment verification (`Path.GetFullPath` prefix check), and explicit user/rule destination approval. |
| Large file transfer memory exhaustion | High | Streaming `FileStream` with pooled 128 KB `ArrayPool<byte>` buffers; zero full-file byte arrays in RAM; supports multi-GB files with byte-offset resume. |
| UI thread freezes during gallery/notification spikes | Medium | Virtualized WPF `VirtualizingStackPanel` grids, SQLite async background batching, thumbnail disk/LRU caching, and throttled UI observable dispatches. |
| Missing `adb` / `scrcpy` binaries on user PC | Medium | Screen Mirroring module auto-discovers bundled `tools/scrcpy`, `PATH`, and Android SDK paths, provides one-click portable path configuration, and displays clear setup diagnostics without crashing any other module. |
