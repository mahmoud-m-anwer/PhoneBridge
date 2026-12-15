# NEXLINK — Setup & Pairing Guide

This guide walks you through installing NEXLINK on Windows 10/11 and Android 7.0+, configuring Android 13–15 permissions cleanly, pairing securely, and setting up optional Bluetooth Call Audio and Screen Mirroring.

---

## 1. Installing NEXLINK on Windows

1. Launch **`dist/windows/NexLinkSetup-1.0.0-win-x64.exe`**.
2. Choose your installation directory (defaults to `%LOCALAPPDATA%\Programs\NEXLINK`, requiring zero administrator elevation) and keep **Create Desktop Shortcut** checked.
3. Click **Install NEXLINK**, then **Launch NEXLINK**.
4. On first launch, Windows Defender Firewall may prompt to allow `NexLink.exe` on **Private Networks**:
   - Check **Private networks** and click **Allow access** so UDP Discovery (`:45990`) and Mutual TLS 1.3 (`:45991` / `:45992`) can accept local connections from your smartphone.

---

## 2. Installing NEXLINK Companion on Android

1. Copy **`dist/android/nexlink-companion-release.apk`** to your Android phone (via USB cable, nearby share, or local download) and install it.
2. **Important for Android 13, 14, and 15+ (Sideloaded APK Restricted Settings):**
   - Starting in Android 13, Android temporarily greys out *Notification Access* and *SMS* permissions for apps installed via APK outside an app store until you unlock Restricted Settings:
   - Open **Android Settings -> Apps -> NEXLINK**.
   - Tap the **3-dot menu** in the top-right corner -> tap **Allow restricted settings** and authenticate with your fingerprint/PIN.
3. Open **NEXLINK** on your phone and go to the **Permissions** tab:
   - Tap **Real-Time Notification Bridge** -> toggle **NEXLINK** ON.
   - Tap **Unrestricted Background Link** -> allow battery optimization exemption.
   - Tap **Calls, SMS, Contacts, Bluetooth & Gallery** -> approve the features you want to bridge to Windows.
   - Follow the manufacturer-specific banner shown at the top of the **Permissions** tab (e.g., *Autostart* on Xiaomi MIUI/HyperOS, *Unrestricted Battery* on Samsung One UI, or *Manual App Launch* on Huawei EMUI).

---

## 3. Pairing Your Phone & PC

Ensure both your Windows PC and Android phone are connected to the **same local router/Wi-Fi** (or connected via USB cable for USB Tunnel mode).

### Method A: Instant QR Code Pairing (Recommended)
1. On Windows, view the **Welcome Onboarding** screen or open **Device Management** in the sidebar.
2. On Android, open the **Bridge** tab -> tap **Scan NEXLINK QR Code** -> point your camera at the QR code on Windows.
3. Both devices verify ECDSA P-256 certificate fingerprints and establish a pinned **Mutual TLS 1.3** session automatically.

### Method B: Local Wi-Fi Discovery + 6-Digit SAS Verification
1. Tap **Scan** under *Discovered on Local Wi-Fi* in the Android app (or click **Scan Network & BT** in Windows *Device Management*).
2. Tap your PC's name.
3. Confirm that the **6-digit cryptographic SAS security code** matches on both screens and click **Approve & Trust**.

### Method C: Offline / High-Speed USB Tunnel (Zero Wi-Fi Required)
1. Enable **Developer Options -> USB Debugging** on your phone and connect a USB cable.
2. In NEXLINK Windows -> **Device Management**, click **USB Tunnel** (runs `adb forward tcp:45991 tcp:45991` and `tcp:45992 tcp:45992`).
3. On Android, enter `127.0.0.1:45991` (or click **Connect IP** on Windows) to communicate over encrypted USB loopback.

---

## 4. Setting Up Two-Way PC Phone Call Audio (Bluetooth HFP)

NEXLINK separates **Call Signaling** (over Wi-Fi/USB TLS) from **Two-Way Voice Audio** (over native Windows Bluetooth Hands-Free Profile):

1. Open **Windows Settings -> Bluetooth & devices -> Add device -> Bluetooth** and pair your Android phone once with your PC.
2. On your phone's Bluetooth settings for your PC, ensure **Calls (Phone audio)** is toggled ON.
3. Open **Calls** in NEXLINK Windows to verify the status banner reads:  
   `Tier 3: Two-Way PC Call Audio Active (Bluetooth HFP)`.

---

## 5. Setting Up Phone Screen Mirroring (`scrcpy` + `adb`)

Screen mirroring is completely optional and uses `adb` + `scrcpy`:

1. Download the official Windows portable release of `scrcpy` and extract it to a folder (e.g., `C:\Tools\scrcpy`).
2. In NEXLINK Windows -> **Screen Mirroring**, click **Configure scrcpy Folder** and select that directory.
3. **For USB Mirroring:** Enable **Developer Options -> USB Debugging** on your phone, connect via USB, and approve the RSA key prompt on your phone screen.
4. **For Wireless Mirroring (Android 11+):**
   - Open **Developer Options -> Wireless debugging** on your phone.
   - Tap **Pair device with pairing code**, enter the `IP:Port` and 6-digit code into Step 1 of NEXLINK's *Wireless Debugging* card, and click **Pair**.
   - Enter the main Wireless Debugging `IP:Port` into Step 2 and click **Connect ADB**, then click **Start Real-Time Mirroring**.
