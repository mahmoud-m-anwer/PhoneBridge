package com.nexlink.companion.features

import android.Manifest
import android.app.NotificationManager
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentUris
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.graphics.Bitmap
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.Ringtone
import android.media.RingtoneManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.BatteryManager
import android.os.Build
import android.os.Environment
import android.os.StatFs
import android.provider.ContactsContract
import android.provider.MediaStore
import android.provider.Telephony
import android.telecom.TelecomManager
import android.telephony.SmsManager
import android.telephony.TelephonyManager
import android.util.Base64
import android.util.Size
import com.nexlink.companion.compatibility.AndroidCompatibilityLayer
import com.nexlink.companion.service.NexLinkConnectionService
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File
import java.time.Instant

class SmsBroadcastReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Telephony.Sms.Intents.SMS_RECEIVED_ACTION) return
        val messages = Telephony.Sms.Intents.getMessagesFromIntent(intent)
        if (messages.isNullOrEmpty()) return
        val sender = messages.first().displayOriginatingAddress ?: "Unknown"
        val fullBody = messages.joinToString("") { it.displayMessageBody ?: "" }
        val ts = messages.first().timestampMillis

        NexLinkConnectionService.activeInstance?.pushIncomingSms(sender, fullBody, ts)
    }
}

class PhoneCallBroadcastReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        when (intent.action) {
            Intent.ACTION_NEW_OUTGOING_CALL -> {
                @Suppress("DEPRECATION")
                val outgoingNum = intent.getStringExtra(Intent.EXTRA_PHONE_NUMBER) ?: ""
                NexLinkConnectionService.activeInstance?.onPhoneCallBroadcast("OUTGOING", outgoingNum)
            }
            TelephonyManager.ACTION_PHONE_STATE_CHANGED -> {
                val stateStr = intent.getStringExtra(TelephonyManager.EXTRA_STATE)
                @Suppress("DEPRECATION")
                val incomingNum = intent.getStringExtra(TelephonyManager.EXTRA_INCOMING_NUMBER) ?: ""
                NexLinkConnectionService.activeInstance?.onPhoneCallBroadcast(stateStr, incomingNum)
            }
        }
    }
}

class AndroidFeatureHandlers(private val context: Context, private val localDeviceId: String) {

    private var activeRingtone: Ringtone? = null

    fun collectDeviceTelemetryJson(): JSONObject {
        val bm = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level = bm?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = bm?.getIntExtra(BatteryManager.EXTRA_SCALE, 100)?.coerceAtLeast(1) ?: 100
        val pct = if (level >= 0) (level * 100) / scale else -1
        val status = bm?.getIntExtra(BatteryManager.EXTRA_STATUS, -1) ?: -1
        val isCharging = status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL
        val plugged = bm?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0
        val tempTenths = bm?.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, 0) ?: 0

        val chargingSource = when (plugged) {
            BatteryManager.BATTERY_PLUGGED_AC -> "AC Fast Charger"
            BatteryManager.BATTERY_PLUGGED_USB -> "USB Port"
            BatteryManager.BATTERY_PLUGGED_WIRELESS -> "Wireless Pad"
            else -> if (isCharging) "Charging" else "Discharging"
        }

        val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager
        val caps = cm?.getNetworkCapabilities(cm.activeNetwork)
        val wifiConnected = caps?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
        val wifiMgr = context.applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager
        @Suppress("DEPRECATION")
        val rssi = wifiMgr?.connectionInfo?.rssi ?: -60

        val tm = context.getSystemService(Context.TELEPHONY_SERVICE) as? TelephonyManager
        val carrier = tm?.networkOperatorName ?: ""
        val signalBars = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            tm?.signalStrength?.level ?: 0
        } else 3

        val stat = StatFs(Environment.getDataDirectory().path)
        val totalBytes = stat.totalBytes
        val freeBytes = stat.availableBytes
        val usedBytes = (totalBytes - freeBytes).coerceAtLeast(0L)

        val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
        val dndActive = nm != null && nm.currentInterruptionFilter != NotificationManager.INTERRUPTION_FILTER_ALL

        val am = context.getSystemService(Context.AUDIO_SERVICE) as? AudioManager
        val ringerMode = when (am?.ringerMode) {
            AudioManager.RINGER_MODE_SILENT -> "Silent"
            AudioManager.RINGER_MODE_VIBRATE -> "Vibrate"
            else -> "Normal"
        }

        return JSONObject().apply {
            put("deviceId", localDeviceId)
            put("batteryPercent", pct)
            put("isCharging", isCharging)
            put("chargingSource", chargingSource)
            put("batteryHealth", "Good")
            put("batteryTemperatureC", tempTenths / 10.0)
            put("wifiConnected", wifiConnected)
            put("wifiSsid", if (wifiConnected) "Connected Wi-Fi" else "")
            put("wifiRssiDbm", rssi)
            put("bluetoothEnabled", android.bluetooth.BluetoothAdapter.getDefaultAdapter()?.isEnabled == true)
            put("bluetoothHfpConnected", AndroidCompatibilityLayer.isBluetoothHfpConnected(context))
            put("cellularOperator", carrier)
            put("networkType", if (caps?.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) == true) "Cellular" else "Wi-Fi")
            put("cellularSignalBars", signalBars)
            put("storageUsedBytes", usedBytes)
            put("storageTotalBytes", totalBytes)
            put("isDndEnabled", dndActive)
            put("ringerMode", ringerMode)
            put("lastSyncedUtc", Instant.now().toString())
        }
    }

    fun executeDeviceCommand(payload: JSONObject): JSONObject {
        val cmd = payload.optString("command")
        val arg = payload.optString("argument")
        val num = payload.optInt("numericValue", -1)
        val flag = payload.optBoolean("boolValue", false)

        return try {
            when (cmd) {
                "ring_start" -> {
                    activeRingtone?.stop()
                    val uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM)
                        ?: RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE)
                    val rt = RingtoneManager.getRingtone(context, uri)
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                        rt.audioAttributes = AudioAttributes.Builder()
                            .setUsage(AudioAttributes.USAGE_ALARM)
                            .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                            .build()
                    }
                    rt.play()
                    activeRingtone = rt
                    resultJson(cmd, true, "Ringing phone alarm stream.")
                }
                "ring_stop" -> {
                    activeRingtone?.stop()
                    activeRingtone = null
                    resultJson(cmd, true, "Stopped ringing.")
                }
                "dnd_set" -> {
                    if (!AndroidCompatibilityLayer.isDndPolicyGranted(context)) {
                        return resultJson(cmd, false, "Do Not Disturb access not yet granted on Android.")
                    }
                    val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
                    nm.setInterruptionFilter(
                        if (flag) NotificationManager.INTERRUPTION_FILTER_PRIORITY
                        else NotificationManager.INTERRUPTION_FILTER_ALL
                    )
                    resultJson(cmd, true, if (flag) "Do Not Disturb enabled." else "Do Not Disturb disabled.")
                }
                "volume_set" -> {
                    val am = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
                    val max = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
                    val target = ((num.coerceIn(0, 100) / 100.0) * max).toInt()
                    am.setStreamVolume(AudioManager.STREAM_MUSIC, target, 0)
                    resultJson(cmd, true, "Media volume updated to $num%.")
                }
                "open_url" -> {
                    if (!arg.startsWith("http://") && !arg.startsWith("https://")) {
                        return resultJson(cmd, false, "Only http:// and https:// links are permitted.")
                    }
                    val viewIntent = Intent(Intent.ACTION_VIEW, Uri.parse(arg)).apply {
                        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    }
                    context.startActivity(viewIntent)
                    resultJson(cmd, true, "Opened URL on phone.")
                }
                "send_text" -> {
                    val cb = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                    cb.setPrimaryClip(ClipData.newPlainText("NEXLINK", arg))
                    resultJson(cmd, true, "Copied text to phone clipboard.")
                }
                "launch_app" -> {
                    val launchIntent = context.packageManager.getLaunchIntentForPackage(arg)
                        ?: return resultJson(cmd, false, "Package is not launchable.")
                    launchIntent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    context.startActivity(launchIntent)
                    resultJson(cmd, true, "Launched application on phone.")
                }
                "bluetooth_enable" -> {
                    val btAdapter = android.bluetooth.BluetoothAdapter.getDefaultAdapter()
                    if (btAdapter != null && !btAdapter.isEnabled) {
                        val btIntent = Intent(android.bluetooth.BluetoothAdapter.ACTION_REQUEST_ENABLE).apply {
                            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                        }
                        runCatching { context.startActivity(btIntent) }.onFailure {
                            context.startActivity(Intent(android.provider.Settings.ACTION_BLUETOOTH_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                        }
                        resultJson(cmd, true, "Prompted phone to enable Bluetooth.")
                    } else {
                        resultJson(cmd, true, "Phone Bluetooth is already enabled.")
                    }
                }
                "speaker_toggle" -> {
                    val am = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
                    @Suppress("DEPRECATION")
                    val nextState = !am.isSpeakerphoneOn
                    @Suppress("DEPRECATION")
                    am.isSpeakerphoneOn = nextState
                    resultJson(cmd, true, if (nextState) "Phone Speakerphone ON" else "Phone Speakerphone OFF")
                }
                else -> resultJson(cmd, false, "Unsupported device command: $cmd")
            }
        } catch (e: Exception) {
            resultJson(cmd, false, e.message ?: "Command failed.")
        }
    }

    fun executeCallCommand(payload: JSONObject): JSONObject {
        val action = payload.optString("action")
        val number = payload.optString("phoneNumber")
        return try {
            when (action) {
                "dial" -> {
                    if (number.isBlank()) return resultJson(action, false, "Phone number is empty.")
                    val uri = Uri.fromParts("tel", number, null)
                    val actionStr = if (AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.CALL_PHONE)) {
                        Intent.ACTION_CALL
                    } else {
                        Intent.ACTION_DIAL
                    }
                    context.startActivity(Intent(actionStr, uri).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                    resultJson(action, true, if (actionStr == Intent.ACTION_CALL) "Dialing $number..." else "Opened dialer with $number.")
                }
                "answer" -> {
                    // 1. Android 8.0+ (API 26+) TelecomManager.acceptRingingCall()
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O &&
                        AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.ANSWER_PHONE_CALLS)
                    ) {
                        val telecom = context.getSystemService(Context.TELECOM_SERVICE) as? TelecomManager
                        @Suppress("DEPRECATION")
                        if (telecom != null) {
                            runCatching {
                                telecom.acceptRingingCall()
                                return resultJson(action, true, "Answered incoming call.")
                            }
                        }
                    }
                    // 2. Android 7/8.1 ITelephony fallback
                    if (tryInvokeITelephony("answerRingingCall")) {
                        return resultJson(action, true, "Answered incoming call via Telephony.")
                    }
                    resultJson(action, false, "Grant Phone / Answer Calls permission on Android.")
                }
                "reject", "end" -> {
                    // 1. Android 9+ (API 28+) TelecomManager.endCall()
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P &&
                        AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.ANSWER_PHONE_CALLS)
                    ) {
                        val telecom = context.getSystemService(Context.TELECOM_SERVICE) as? TelecomManager
                        @Suppress("DEPRECATION")
                        if (telecom != null && runCatching { telecom.endCall() }.getOrDefault(false)) {
                            return resultJson(action, true, "Call ended.")
                        }
                    }
                    // 2. Android 7.0 - 8.1 (API 24-27, including Huawei DUB-LX1!) ITelephony.endCall()
                    if (tryInvokeITelephony("endCall")) {
                        return resultJson(action, true, "Call ended via Telephony.")
                    }
                    resultJson(action, false, "Could not end call automatically on this Android version.")
                }
                "mute_toggle" -> {
                    val am = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
                    am.isMicrophoneMute = !am.isMicrophoneMute
                    resultJson(action, true, if (am.isMicrophoneMute) "Microphone muted." else "Microphone unmuted.")
                }
                else -> resultJson(action, false, "Unsupported call action: $action")
            }
        } catch (e: Exception) {
            resultJson(action, false, e.message ?: "Call action failed.")
        }
    }

    private fun tryInvokeITelephony(methodName: String): Boolean {
        return try {
            val tm = context.getSystemService(Context.TELEPHONY_SERVICE) as? TelephonyManager ?: return false
            val getITelephony = tm.javaClass.getDeclaredMethod("getITelephony").apply { isAccessible = true }
            val iTelephony = getITelephony.invoke(tm) ?: return false
            val targetMethod = iTelephony.javaClass.getDeclaredMethod(methodName).apply { isAccessible = true }
            val res = targetMethod.invoke(iTelephony)
            (res as? Boolean) ?: true
        } catch (_: Exception) {
            false
        }
    }

    fun lookupContactNameByNumber(phoneNumber: String): String {
        if (phoneNumber.isBlank() || !AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.READ_CONTACTS)) {
            return phoneNumber
        }
        return try {
            val uri = Uri.withAppendedPath(ContactsContract.PhoneLookup.CONTENT_FILTER_URI, Uri.encode(phoneNumber))
            context.contentResolver.query(
                uri,
                arrayOf(ContactsContract.PhoneLookup.DISPLAY_NAME),
                null,
                null,
                null
            )?.use { c ->
                if (c.moveToFirst()) c.getString(0)?.takeIf { it.isNotBlank() } else null
            } ?: phoneNumber
        } catch (_: Exception) {
            phoneNumber
        }
    }

    fun queryContactsJson(): JSONArray {
        val arr = JSONArray()
        if (!AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.READ_CONTACTS)) return arr
        val map = linkedMapOf<String, Pair<String, MutableList<String>>>()

        context.contentResolver.query(
            ContactsContract.CommonDataKinds.Phone.CONTENT_URI,
            arrayOf(
                ContactsContract.CommonDataKinds.Phone.CONTACT_ID,
                ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME,
                ContactsContract.CommonDataKinds.Phone.NUMBER
            ),
            null,
            null,
            "${ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME} ASC"
        )?.use { c ->
            while (c.moveToNext() && map.size < 5000) {
                val id = c.getString(0) ?: continue
                val name = c.getString(1)?.trim()?.takeIf { it.isNotEmpty() } ?: continue
                val num = c.getString(2)?.trim()?.takeIf { it.isNotEmpty() } ?: continue
                val entry = map.getOrPut(id) { name to mutableListOf() }
                if (!entry.second.contains(num)) entry.second.add(num)
            }
        }

        // Prioritize contacts with actual human names (Arabic/English letters) ahead of raw phone-number entries
        val sortedEntries = map.entries.sortedWith(
            compareBy<Map.Entry<String, Pair<String, MutableList<String>>>> { entry ->
                val n = entry.value.first
                when {
                    n.firstOrNull()?.isLetter() == true -> 0
                    n.any { it.isLetter() } -> 1
                    else -> 2
                }
            }.thenBy(String.CASE_INSENSITIVE_ORDER) { it.value.first }
        )

        for ((id, pair) in sortedEntries) {
            arr.put(
                JSONObject().apply {
                    put("contactId", id)
                    put("deviceId", localDeviceId)
                    put("displayName", pair.first)
                    put("phoneNumbers", JSONArray(pair.second))
                    put("emails", JSONArray())
                    put("updatedAtUtc", Instant.now().toString())
                }
            )
        }
        return arr
    }

    fun queryCallHistoryJson(limit: Int = 80): JSONArray {
        val arr = JSONArray()
        if (!AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.READ_CALL_LOG)) return arr

        context.contentResolver.query(
            android.provider.CallLog.Calls.CONTENT_URI,
            arrayOf(
                android.provider.CallLog.Calls._ID,
                android.provider.CallLog.Calls.NUMBER,
                android.provider.CallLog.Calls.CACHED_NAME,
                android.provider.CallLog.Calls.TYPE,
                android.provider.CallLog.Calls.DATE,
                android.provider.CallLog.Calls.DURATION
            ),
            null,
            null,
            "${android.provider.CallLog.Calls.DATE} DESC"
        )?.use { c ->
            var count = 0
            while (c.moveToNext() && count < limit) {
                count++
                val id = c.getString(0) ?: continue
                val num = c.getString(1)?.takeIf { it.isNotBlank() } ?: "Unknown"
                val name = c.getString(2)?.takeIf { it.isNotBlank() } ?: num
                val typeInt = c.getInt(3)
                val dateMs = c.getLong(4)
                val durationSec = c.getInt(5)
                val direction = when (typeInt) {
                    android.provider.CallLog.Calls.OUTGOING_TYPE -> "outgoing"
                    android.provider.CallLog.Calls.MISSED_TYPE,
                    android.provider.CallLog.Calls.REJECTED_TYPE -> "missed"
                    else -> "incoming"
                }
                arr.put(
                    JSONObject().apply {
                        put("id", "call-$id")
                        put("deviceId", localDeviceId)
                        put("phoneNumber", num)
                        put("contactName", name)
                        put("direction", direction)
                        put("timestampUtc", Instant.ofEpochMilli(dateMs).toString())
                        put("durationSeconds", durationSec)
                    }
                )
            }
        }
        return arr
    }

    fun querySmsThreadsJson(): JSONArray {
        val arr = JSONArray()
        if (!AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.READ_SMS)) return arr
        val seenThreads = hashSetOf<String>()

        context.contentResolver.query(
            Telephony.Sms.CONTENT_URI,
            arrayOf(Telephony.Sms.THREAD_ID, Telephony.Sms.ADDRESS, Telephony.Sms.BODY, Telephony.Sms.DATE, Telephony.Sms.READ),
            null,
            null,
            "${Telephony.Sms.DATE} DESC"
        )?.use { c ->
            while (c.moveToNext() && seenThreads.size < 100) {
                val tid = c.getString(0) ?: continue
                if (!seenThreads.add(tid)) continue
                val addr = c.getString(1) ?: "Unknown"
                val body = c.getString(2) ?: ""
                val dateMs = c.getLong(3)
                val isRead = c.getInt(4) != 0
                arr.put(
                    JSONObject().apply {
                        put("threadId", tid)
                        put("deviceId", localDeviceId)
                        put("address", addr)
                        put("contactName", addr)
                        put("snippet", body)
                        put("unreadCount", if (isRead) 0 else 1)
                        put("lastMessageUtc", Instant.ofEpochMilli(dateMs).toString())
                    }
                )
            }
        }
        return arr
    }

    fun querySmsMessagesForThreadJson(threadId: String, limit: Int = 100): JSONArray {
        val arr = JSONArray()
        if (!AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.READ_SMS)) return arr
        context.contentResolver.query(
            Telephony.Sms.CONTENT_URI,
            arrayOf(Telephony.Sms._ID, Telephony.Sms.ADDRESS, Telephony.Sms.BODY, Telephony.Sms.DATE, Telephony.Sms.TYPE),
            "${Telephony.Sms.THREAD_ID} = ?",
            arrayOf(threadId),
            "${Telephony.Sms.DATE} DESC"
        )?.use { c ->
            var count = 0
            while (c.moveToNext() && count < limit) {
                count++
                val id = c.getString(0) ?: continue
                val addr = c.getString(1) ?: ""
                val body = c.getString(2) ?: ""
                val dateMs = c.getLong(3)
                val type = c.getInt(4)
                arr.put(
                    JSONObject().apply {
                        put("messageId", id)
                        put("threadId", threadId)
                        put("deviceId", localDeviceId)
                        put("address", addr)
                        put("body", body)
                        put("timestampUtc", Instant.ofEpochMilli(dateMs).toString())
                        put("isOutgoing", type != Telephony.Sms.MESSAGE_TYPE_INBOX)
                        put("deliveryStatus", "Delivered")
                        put("isRead", true)
                    }
                )
            }
        }
        return arr
    }

    fun sendSmsMessage(address: String, body: String): JSONObject {
        if (!AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.SEND_SMS)) {
            return resultJson("sms.send", false, "SEND_SMS permission is not granted on Android.")
        }
        return try {
            val smsManager: SmsManager = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                context.getSystemService(SmsManager::class.java)
            } else {
                @Suppress("DEPRECATION")
                SmsManager.getDefault()
            }
            val parts = smsManager.divideMessage(body)
            if (parts.size > 1) {
                smsManager.sendMultipartTextMessage(address, null, parts, null, null)
            } else {
                smsManager.sendTextMessage(address, null, body, null, null)
            }
            resultJson("sms.send", true, "SMS sent to $address")
        } catch (e: Exception) {
            resultJson("sms.send", false, e.message ?: "Failed to send SMS.")
        }
    }

    fun listStorageDirectory(rootCategory: String, relativePath: String): JSONObject {
        val baseDir: File = when (rootCategory) {
            "Download" -> Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS)
            "DCIM" -> Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DCIM)
            "Pictures" -> Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES)
            "Documents" -> Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOCUMENTS)
            "Music" -> Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_MUSIC)
            "Movies" -> Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_MOVIES)
            else -> Environment.getExternalStorageDirectory()
        }

        val cleanRel = relativePath.trimStart('/', '\\').replace("..", "")
        val target = if (cleanRel.isEmpty()) baseDir else File(baseDir, cleanRel)
        val entries = JSONArray()

        if (target.exists() && target.isDirectory && target.canonicalPath.startsWith(baseDir.canonicalPath)) {
            target.listFiles()?.sortedWith(compareBy({ !it.isDirectory }, { it.name.lowercase() }))?.forEach { f ->
                val rel = f.canonicalPath.removePrefix(baseDir.canonicalPath).trimStart('/', '\\')
                entries.put(
                    JSONObject().apply {
                        put("name", f.name)
                        put("relativePath", rel)
                        put("rootCategory", rootCategory)
                        put("isDirectory", f.isDirectory)
                        put("sizeBytes", if (f.isFile) f.length() else 0L)
                        put("lastModifiedUtc", Instant.ofEpochMilli(f.lastModified()).toString())
                    }
                )
            }
        }

        return JSONObject().apply {
            put("rootCategory", rootCategory)
            put("relativePath", cleanRel)
            put("entries", entries)
        }
    }

    fun queryRecentGalleryJson(offset: Int = 0, limit: Int = 60): JSONArray {
        val arr = JSONArray()
        if (!AndroidCompatibilityLayer.hasPhotoGalleryPermission(context)) return arr

        context.contentResolver.query(
            MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
            arrayOf(
                MediaStore.Images.Media._ID,
                MediaStore.Images.Media.DISPLAY_NAME,
                MediaStore.Images.Media.MIME_TYPE,
                MediaStore.Images.Media.WIDTH,
                MediaStore.Images.Media.HEIGHT,
                MediaStore.Images.Media.SIZE,
                MediaStore.Images.Media.DATE_TAKEN
            ),
            null,
            null,
            "${MediaStore.Images.Media.DATE_TAKEN} DESC"
        )?.use { c ->
            if (!c.moveToPosition(offset)) return arr
            var count = 0
            do {
                val id = c.getLong(0)
                val name = c.getString(1) ?: "IMG_$id.jpg"
                val mime = c.getString(2) ?: "image/jpeg"
                val w = c.getInt(3)
                val h = c.getInt(4)
                val sz = c.getLong(5)
                val dt = c.getLong(6).takeIf { it > 0 } ?: System.currentTimeMillis()
                arr.put(
                    JSONObject().apply {
                        put("mediaId", "img:$id")
                        put("deviceId", localDeviceId)
                        put("fileName", name)
                        put("mimeType", mime)
                        put("isVideo", false)
                        put("width", w)
                        put("height", h)
                        put("durationMs", 0L)
                        put("sizeBytes", sz)
                        put("dateTakenUtc", Instant.ofEpochMilli(dt).toString())
                    }
                )
                count++
            } while (c.moveToNext() && count < limit)
        }
        return arr
    }

    fun loadMediaThumbnailBase64(mediaId: String, maxDim: Int = 280): String? {
        if (!mediaId.startsWith("img:")) return null
        val numericId = mediaId.removePrefix("img:").toLongOrNull() ?: return null
        val uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, numericId)
        return try {
            val bmp: Bitmap = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                context.contentResolver.loadThumbnail(uri, Size(maxDim, maxDim), null)
            } else {
                @Suppress("DEPRECATION")
                MediaStore.Images.Thumbnails.getThumbnail(
                    context.contentResolver,
                    numericId,
                    MediaStore.Images.Thumbnails.MINI_KIND,
                    null
                ) ?: return null
            }
            val baos = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.JPEG, 78, baos)
            Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
        } catch (_: Exception) {
            null
        }
    }

    private fun resultJson(command: String, success: Boolean, message: String): JSONObject =
        JSONObject().apply {
            put("command", command)
            put("success", success)
            put("message", message)
        }
}
