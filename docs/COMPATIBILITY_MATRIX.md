# NEXLINK — Android & Manufacturer Compatibility Matrix

> **Honesty & Engineering Transparency Policy:** This matrix documents exact Android API boundaries, permission requirements, OEM behaviors, and hardware transport constraints. NEXLINK dynamically probes these capabilities at runtime via `AndroidCompatibilityLayer` and surfaces accurate status badges in both applications.

---

## 1. Android OS Version Compatibility Matrix

| Feature | Android 7.0–7.1 (API 24–25) | Android 8.0–9.0 (API 26–28) | Android 10 (API 29) | Android 11–12L (API 30–32) | Android 13–15+ (API 33–35) | Technical Notes & Required Permissions |
| :--- | :---: | :---: | :---: | :---: | :---: | :--- |
| **LAN Wi-Fi Discovery & TLS 1.3** | Supported (TLS 1.2 ECDHE-GCM) | Supported (TLS 1.2/1.3) | Full TLS 1.3 | Full TLS 1.3 | Full TLS 1.3 | Requires local subnet reachability (AP isolation disabled). |
| **QR & Manual SAS Pairing** | Full | Full | Full | Full | Full | Pure-Kotlin QR decoder + CameraX; zero Google Play Services lock-in. |
| **Real-Time Notifications** | Full | Full + Channels | Full | Full | Full | Requires manual **Notification Access** (`BIND_NOTIFICATION_LISTENER_SERVICE`). Note: Sideloaded APKs on Android 13+ require toggling "Allow restricted settings" in App Info first. |
| **Notification Quick Reply** | Full | Full | Full | Full | Full | Works for any app publishing `RemoteInput` actions (WhatsApp, Telegram, Signal, Messages, Slack, Discord). |
| **Bidirectional Dismissal** | Full | Full | Full | Full | Full | Dismisses clearable notifications via `cancelNotification(key)`. Ongoing foreground service notifications cannot be dismissed by Android design. |
| **Incoming Call Detection & Caller ID** | Full | Full | Full | Full | Full | Requires `READ_PHONE_STATE` + `READ_CALL_LOG` (mandatory on API 28+ for phone number) + `READ_CONTACTS`. |
| **Outgoing Call Dialing** | Full | Full | Full | Full | Full | `CALL_PHONE` places call directly; falls back to dialer prepopulation (`ACTION_DIAL`) if denied. |
| **Answer / Reject Call Control** | Notification Action / InCallRole | `acceptRingingCall` + Notification Action | Notification Action + `InCallService` Role | Notification Action + `InCallService` Role | Notification Action + `InCallService` Role | `TelecomManager.endCall()` is restricted on API 29+ unless Default Dialer / `InCallService`; NEXLINK uses Notification Action `PendingIntent` + `InCallService` and reports exact capability tier per call. |
| **Two-Way PC Call Audio** | Via BT HFP | Via BT HFP | Via BT HFP | Via BT HFP | Via BT HFP | Requires Bluetooth Classic pairing between phone & Windows 10 (2004+)/11 PC with HFP-capable Bluetooth adapter. |
| **SMS View & Send** | Full | Full | Full | Full | Full (with Restricted Settings unlock) | Uses `READ_SMS` + `SEND_SMS` (`SmsManager`); if user declines SMS DB access, incoming SMS replies still work via Notification Quick Reply. |
| **Contacts Sync** | Full | Full | Full | Full | Full | Requires `READ_CONTACTS`. |
| **Clipboard (PC -> Phone)** | Real-Time | Real-Time | Real-Time | Real-Time | Real-Time (OS shows paste toast) | Written directly by NEXLINK service upon authenticated push. |
| **Clipboard (Phone -> PC)** | Automatic Background | Automatic Background | Foreground / QS Tile / Notification Action / Share | Foreground / QS Tile / Notification Action / Share | Foreground / QS Tile / Notification Action / Share | Android 10+ blocks background `ClipboardManager` reads; NEXLINK provides Quick Settings Tile, Persistent Notification Action, App Focus Auto-Sync, and Share Target. |
| **Photo & Video Gallery** | Full (`READ_EXTERNAL_STORAGE`) | Full (`READ_EXTERNAL_STORAGE`) | Scoped `MediaStore` | Scoped `MediaStore` | Granular `READ_MEDIA_IMAGES` / `READ_MEDIA_VIDEO` ( + Selected Photos on API 34+) | Uses on-demand thumbnails (`loadThumbnail`) without downloading full gallery. |
| **File Explorer & Transfers** | Full Storage | Full Storage | SAF + MediaStore + Downloads | SAF DocumentTree / `MANAGE_EXTERNAL_STORAGE` optional | SAF DocumentTree / MediaStore | Supports user-granted SAF folders + Downloads + Transfer Sandbox across all versions. |
| **Ring Phone / Media Control / Volume / DND** | Full | Full | Full | Full | Full | DND toggle requires `ACCESS_NOTIFICATION_POLICY` grant. |
| **USB Screen Mirroring (`scrcpy`)** | Full | Full | Full | Full | Full + Audio (Android 11+) | Requires Developer Options -> USB Debugging authorization on phone + `adb`/`scrcpy` on PC. |
| **Wireless Screen Mirroring** | ADB TCP/IP (`:5555`) | ADB TCP/IP (`:5555`) | ADB TCP/IP (`:5555`) | Native Wireless Debugging (`adb pair`) | Native Wireless Debugging (`adb pair`) | Android 11+ supports cable-free QR/6-digit Wireless Debugging pairing directly from NEXLINK UI. |

---

## 2. Device Manufacturer (OEM) Compatibility Notes

| Manufacturer / OS Skin | Supported | OEM-Specific Behavior & Built-in NEXLINK Mitigation |
| :--- | :---: | :--- |
| **Google Pixel (Pixel UI / Stock AOSP)** | Primary | Reference behavior. On Android 13–15 sideloading, user enables "Allow restricted settings" in App Info -> 3-dot menu before toggling Notification Access & SMS. |
| **Samsung (One UI 1.0 – 7.0)** | Primary | One UI puts unused apps into "Deep Sleep". NEXLINK detects `samsung` manufacturer and guides user to set Battery -> **Unrestricted**. Link to Windows does not conflict with NEXLINK ports (`:45990–45992`). |
| **Xiaomi / Redmi / POCO (MIUI / HyperOS)** | Primary | MIUI/HyperOS enforces two extra toggles: **Autostart** and **"USB Debugging (Security settings)"** (needed for mouse/keyboard input injection in `scrcpy`). NEXLINK explicitly detects Xiaomi/Redmi/POCO and displays dedicated setup instructions for both toggles. |
| **OPPO / Realme / OnePlus (ColorOS / Realme UI / OxygenOS)** | Primary | Aggressive background freeze + "Disable Permission Monitoring" developer toggle needed for `scrcpy` touch control on some ColorOS builds. Detected and documented in-app. |
| **Motorola (My UX / Hello UI)** | Primary | Near-AOSP behavior; standard unrestricted battery setting keeps persistent TLS socket stable. |
| **Huawei (EMUI / HarmonyOS Android Layer)** | Supported | Many Huawei devices lack Google Play Services (GMS). NEXLINK intentionally avoids Firebase/FCM/GMS Play Services dependencies — QR scanning, discovery, TLS networking, and notifications are 100% GMS-free! Requires disabling Huawei "App Launch -> Manage automatically". |
| **Nothing / Asus / Sony / Nokia** | Primary | Standard AOSP APIs; full compatibility. |
