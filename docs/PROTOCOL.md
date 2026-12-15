# NEXLINK Wire & Security Protocol Specification (`v1.0`)

## 1. Security Model Overview

NEXLINK enforces **end-to-end local transport encryption** and **cryptographic device identity** across all network sessions:

1. **Device Identity:**
   - On first launch, both NEXLINK Windows and NEXLINK Android generate a unique `DeviceId` (UUIDv4) and a long-lived **ECDSA P-256 (`secp256r1`) keypair** wrapped in a self-signed X.509v3 certificate (`CN=<DeviceId>`, validity 10 years).
   - On Windows, the private key (`PKCS#8`) is encrypted at rest using **Windows DPAPI (`ProtectedData.Protect` with `DataProtectionScope.CurrentUser`)**.
   - On Android, the private key is stored inside the **Android Keystore** (or EncryptedSharedPreferences fallback on legacy API 24 devices with broken hardware keystore implementations).
   - A device's canonical **Certificate Fingerprint** is `SHA-256(DER(Certificate))` formatted as uppercase hex.

2. **Mutual TLS 1.3 Handshake:**
   - Every control connection (`TCP :45991`) and binary transfer stream (`TCP :45992`) upgrades immediately to **TLS 1.3** (with TLS 1.2 ECDHE-ECDSA-AES256-GCM-SHA384 fallback exclusively for Android 7–9 devices whose BoringSSL predates TLS 1.3).
   - **Both client and server present their X.509 client/server certificates (`Mutual TLS`)**.
   - For **already-trusted devices**, the peer's certificate `SHA-256` fingerprint MUST match the pinned fingerprint stored in the local `TrustedDevices` database; otherwise the socket is terminated immediately.
   - For **unpaired devices**, only `pair.request`, `pair.challenge`, `pair.confirm`, and `pair.reject` packets are permitted inside an unauthenticated sandbox state with a strict 60-second timeout and rate limiter.

3. **Out-of-Band Pairing Verification (QR Code & Manual SAS Code):**
   - **QR Code Pairing Mode:**
     - Windows generates a cryptographically random 256-bit `PairingToken` (valid for 120 seconds, single-use) and renders a QR code encoding:
       ```json
       {
         "proto": "nexlink.pair.v1",
         "deviceId": "8f14e45f-...",
         "deviceName": "DESKTOP-NEXLINK",
         "endpoints": ["192.168.1.42:45991"],
         "certFp": "A3F9...82B1",
         "token": "base64url-32-bytes",
         "exp": 1795619000
       }
       ```
     - Android scans the QR code, connects to `endpoint`, verifies `SHA-256(ServerCert) == certFp` (eliminating MITM), and presents `HMAC-SHA256(token, ClientCertFp || ServerCertFp)` in `pair.request`. Both sides immediately establish mutual certificate pinning.
   - **Manual 6-Digit Pairing Code (SAS Verification):**
     - When pairing via LAN discovery without a camera, both peers compute a deterministic **Short Authentication String (SAS)** over the TLS handshake certificates and nonces:
       `SAS = Truncate6Digits(SHA-256("NEXLINK-SAS-V1" || Sort(CertFpA, CertFpB) || NonceA || NonceB))`
     - Both Windows and Android display the 6-digit code (or require typing the peer's ephemeral 6-digit pairing PIN verified via HMAC commitment) and require **explicit user confirmation** before writing the certificate fingerprint to `TrustedDevices`.

---

## 2. Discovery Protocol (UDP `:45990`)

- **Multicast Group:** `239.255.77.88:45990` + Directed Subnet Broadcast (`x.x.x.255:45990`).
- **Cadence:** Event-driven on network interface up / app open / manual "Scan", plus low-frequency beacon every 15 seconds while unpaired discovery mode is active (zero polling spam when idle/connected).
- **Beacon Packet (UTF-8 JSON, max 1024 bytes):**
```json
{
  "schema": "nexlink.discovery.v1",
  "deviceId": "d4e2a910-4b11-4c9e-9b2a-918273645001",
  "deviceName": "Pixel 8 Pro",
  "platform": "android",
  "model": "Pixel 8 Pro",
  "manufacturer": "Google",
  "osVersion": "14",
  "apiLevel": 34,
  "controlPort": 45991,
  "transferPort": 45992,
  "certFingerprint": "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08",
  "timestamp": 1795615200000
}
```
*Note: Zero personal data, phone numbers, or pairing codes are ever broadcast in UDP discovery beacons.*

---

## 3. Control Channel Framing (TLS `:45991`)

All messages over the persistent TLS 1.3 control socket use **Length-Prefixed UTF-8 JSON Envelopes** for deterministic framing, zero HTTP overhead, and high throughput:

```text
+-----------------------------------+----------------------------------------+
| Payload Length (4 bytes, UInt32BE)| UTF-8 JSON Envelope (N bytes, <= 8 MB) |
+-----------------------------------+----------------------------------------+
```

### Envelope Structure
```json
{
  "id": "msg-uuid-v4",
  "type": "notification.posted",
  "timestamp": 1795615205123,
  "sourceDeviceId": "android-device-uuid",
  "targetDeviceId": "windows-device-uuid",
  "correlationId": null,
  "payload": { }
}
```

### Standardized Message Types (`v1.0`)

#### A. Session, Pairing & Capabilities
- `pair.request` / `pair.challenge` / `pair.confirm` / `pair.reject` / `pair.unpair`
- `session.hello` / `session.hello.ack` (authenticates pinned session, exchanges `DeviceCapabilities` bitmask & OS metadata)
- `session.ping` / `session.pong` (every 20s idle keepalive; measures exact RTT ms for connection quality indicator)

#### B. Device Telemetry & Remote Control
- `device.status` (battery %, charging, battery health/temp, Wi-Fi SSID/RSSI, Bluetooth state, cellular carrier & signal bars, storage used/total, DND state, ringer mode)
- `device.command` (`ring_start`, `ring_stop`, `locate_request`, `dnd_set`, `volume_set`, `open_url`, `send_text`, `launch_app`, `sync_request`)
- `device.command.result` (success, message, optional location/state payload)
- `device.apps.list` (installed launchable apps + cached icons)

#### C. Notification Center
- `notification.posted` (key, packageName, appName, appIconBase64 [if unseen hash], title, text, bigText, category, groupKey, timestamp, isClearable, isSensitive, actions[], supportsReply, replyLabel)
- `notification.removed` (key, reason)
- `notification.snapshot` (initial batch of active notifications upon connect)
- `notification.dismiss` (Windows -> Android: dismiss single `key` or `dismiss_all`)
- `notification.reply` (Windows -> Android: `key`, `replyText` -> executes `RemoteInput`)
- `notification.reply.result` (delivery confirmation / failure reason)

#### D. Phone Calls
- `call.state` (callId, state [`ringing` | `dialing` | `active` | `holding` | `disconnected`], direction [`incoming` | `outgoing`], phoneNumber, contactName, contactPhotoBase64, startedAt, capabilities [`canAnswer`, `canReject`, `canEnd`, `canMute`, `hasBtHfpAudio`])
- `call.history.sync` (recent call log entries)
- `call.command` (`dial`, `answer`, `reject`, `end`, `mute_set`, `speaker_set`, `volume_set`)
- `call.command.result` (execution result + capability fallback diagnostics)

#### E. SMS & Contacts
- `contacts.sync.request` / `contacts.sync.batch` (contactId, displayName, phoneNumbers[], emails[], photoThumbnailBase64, updatedAt)
- `sms.threads.request` / `sms.threads.batch` (threadId, address, contactName, snippet, unreadCount, timestamp)
- `sms.messages.request` / `sms.messages.batch` (messageId, threadId, address, body, timestamp, box [`inbox` | `sent` | `failed`], read)
- `sms.received` (real-time incoming SMS push)
- `sms.send` (Windows -> Android: `address`, `body`, `threadId`, optional small attachment ref)
- `sms.send.result` (sent / delivered / permission_denied)

#### F. Clipboard Synchronization
- `clipboard.push` (contentType [`text/plain` | `image/png`], textContent, imageBase64 / streamTransferId, sha256, originTimestamp)

#### G. Photo & Media Gallery + Media Playback Control
- `gallery.list.request` / `gallery.list.response` (paged `MediaItem` metadata: mediaId, fileName, mimeType, mediaType [`photo` | `video`], width, height, durationMs, sizeBytes, dateTaken)
- `gallery.thumbnail.request` / `gallery.thumbnail.response` (mediaId, maxDimension, jpegBase64)
- `gallery.download.request` (initiates binary stream on `:45992` for full-res photo/video)
- `media.session.state` (active player packageName, appName, title, artist, album, albumArtBase64, isPlaying, positionMs, durationMs, volume, maxVolume)
- `media.session.command` (`play`, `pause`, `play_pause`, `next`, `previous`, `seek`, `volume`)

#### H. File Explorer & Binary Transfer Channel (`TLS :45992`)
- `fs.list.request` / `fs.list.response` (browse safe Android roots: `InternalShared`, `DCIM`, `Pictures`, `Download`, `Documents`, `Music`, `Movies` -> entries with name, relativePath, isDirectory, sizeBytes, lastModified)
- `transfer.offer` (transferId, batchId, direction, relativePath, fileName, sizeBytes, sha256, mimeType, resumeOffsetBytes)
- `transfer.accept` / `transfer.reject` / `transfer.pause` / `transfer.cancel` / `transfer.complete`
- **Binary Transfer Socket (`TLS :45992`):**
  1. Connecting peer upgrades to Mutual TLS 1.3 (validating pinned `certFingerprint`).
  2. Sends Length-Prefixed JSON Header: `{"transferId":"...","offsetBytes":0,"lengthBytes":10485760}`.
  3. Receiver replies with `{"status":"ready","resumeOffsetBytes":0}`.
  4. Sender streams raw binary file bytes from `resumeOffsetBytes` to EOF using 128 KB chunks.
  5. Receiver computes incremental `SHA-256` on the fly, verifies exact hash match, atomically renames `.nexpart` temp file to final validated path, and emits `transfer.complete`.
