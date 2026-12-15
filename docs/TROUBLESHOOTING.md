# NEXLINK — Troubleshooting Guide

---

## 1. Devices Cannot Discover Each Other on Wi-Fi

- **Check AP / Client Isolation:** Guest Wi-Fi networks, university/hotel Wi-Fi, and routers with "AP Isolation" block peer-to-peer LAN packets between wireless devices. Switch to a private home/office network or use **USB Tunnel Mode** (`Device Management -> USB Tunnel`).
- **Windows Firewall Profile:** Ensure your Wi-Fi or Ethernet connection in Windows is set to **Private network** (not Public), and that `NexLink.exe` is allowed on UDP port `45990` and TCP ports `45991`–`45992`.
- **VPN Split Tunneling:** Full-tunnel VPNs on either Android or Windows may route RFC1918 local subnet traffic (`192.168.x.x` / `10.x.x.x`) into the VPN interface. Enable "Allow LAN traffic" / split tunneling in your VPN client, or scan the QR code after whitelisting local LAN.

---

## 2. Notifications Stop Arriving When Phone Screen Is Off

Aggressive OEM battery savers can suspend background network sockets if NEXLINK is not exempted:

- **Samsung (One UI):** Go to *Settings -> Apps -> NEXLINK -> Battery* -> select **Unrestricted**. Also check *Settings -> Battery -> Background usage limits -> Never auto sleeping apps* and add NEXLINK.
- **Xiaomi / Redmi / POCO (MIUI / HyperOS):** Enable **Autostart** in *App Info* and set *Battery saver* to **No restrictions**.
- **OPPO / Realme / OnePlus:** Enable **Allow background activity** and **Allow auto-launch** in *App Info -> Battery usage*.
- **Huawei (EMUI / HarmonyOS):** Go to *Settings -> Battery -> App launch*, toggle OFF *Manage automatically* for NEXLINK, and enable all three background switches.
- **Notification Access Reset After App Update (Android 13+):** Toggle *Settings -> Special app access -> Notification access -> NEXLINK* OFF and back ON to re-bind `NotificationListenerService`.

---

## 3. Phone Calls Ring on Windows, But Voice Audio Stays on the Phone

NEXLINK reports your exact call capability tier in the **Calls** tab:
- **Tier 1 / Tier 2 (`CallControlOnly`):** Call notifications, Caller ID, dialing, and answer/decline controls work over Wi-Fi/USB, but Bluetooth Hands-Free Profile (HFP) voice is not connected.
- **Fix for Tier 3 (`FullTwoWayBluetoothHfp`):**
  1. Ensure your PC has a Bluetooth 4.2+ / 5.x adapter with Windows Hands-Free drivers enabled (`Device Manager -> Sound, video and game controllers` or `Bluetooth`).
  2. Pair your phone and PC in **Windows Bluetooth Settings** and verify **Phone calls** is enabled in the paired device's properties on your smartphone.
  3. Click **Connect BT Audio** in NEXLINK's **Calls** view.
- **Answer / End Call Button Limitations on Android 10+:** Some OEM dialers block `TelecomManager.endCall()` unless an app holds the `InCallService` / Default Dialer role or invokes the call notification's action button. Grant **Notification Access** + **Phone (`ANSWER_PHONE_CALLS`)** permissions so NEXLINK can invoke incoming call notification `PendingIntent` actions reliably.

---

## 4. Android Clipboard Does Not Automatically Push to Windows in Background

- **Why:** Starting in **Android 10 (API 29)**, Google removed background `ClipboardManager` read access across the entire Android OS for privacy.
- **How to Send Clipboard on Android 10–15:**
  1. Pull down Quick Settings and add the **NEXLINK "Send Clipboard to PC"** Quick Settings Tile for instant 1-tap sync.
  2. Tap **Send Clipboard** directly on the persistent NEXLINK notification in your notification shade.
  3. Highlight text in any Android app -> tap **Share -> NEXLINK**.
  4. Bring the NEXLINK Android app to the foreground and tap **Clipboard**.
- *(Note: Copying on Windows -> Pasting on Android works automatically in real time with zero extra taps!)*

---

## 5. Screen Mirroring (`scrcpy`) Shows "Unauthorized" or Mouse Clicks Do Not Register

- **`unauthorized` status:** Unlock your phone while plugged in via USB and check **"Always allow from this computer"** -> **Allow** on the USB Debugging RSA popup.
- **Mouse/Keyboard Input Blocked on Xiaomi (MIUI / HyperOS):** Open *Developer Options* on your Xiaomi/Redmi/POCO phone, scroll down, and enable **USB debugging (Security settings)** (requires a SIM card/Mi Account sign-in once on MIUI).
- **Mouse/Keyboard Input Blocked on OPPO / Realme:** Enable **Disable permission monitoring** near the bottom of *Developer Options*.
