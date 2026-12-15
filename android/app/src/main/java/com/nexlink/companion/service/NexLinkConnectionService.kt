package com.nexlink.companion.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentUris
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.provider.MediaStore
import android.telephony.PhoneStateListener
import android.telephony.TelephonyCallback
import android.telephony.TelephonyManager
import androidx.core.app.NotificationCompat
import com.nexlink.companion.MainActivity
import com.nexlink.companion.compatibility.AndroidCompatibilityLayer
import com.nexlink.companion.data.NexLinkAndroidDatabase
import com.nexlink.companion.data.TrustedPcRecord
import com.nexlink.companion.features.AndroidFeatureHandlers
import com.nexlink.companion.network.AndroidTransportEngine
import com.nexlink.companion.network.PendingSasApproval
import com.nexlink.companion.protocol.ProtocolEnvelope
import com.nexlink.companion.security.AndroidCryptoIdentity
import com.nexlink.companion.security.AndroidLocalIdentity
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import java.time.Instant

class NexLinkConnectionService : Service() {

    companion object {
        const val CHANNEL_ID = "nexlink_connected_device_channel"
        const val NOTIFICATION_ID = 4599
        const val ACTION_DISCONNECT = "com.nexlink.companion.ACTION_DISCONNECT"

        @Volatile
        var activeInstance: NexLinkConnectionService? = null
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    lateinit var identity: AndroidLocalIdentity
        private set
    lateinit var database: NexLinkAndroidDatabase
        private set
    lateinit var transport: AndroidTransportEngine
        private set
    lateinit var features: AndroidFeatureHandlers
        private set

    private val _sasPrompt = MutableStateFlow<PendingSasApproval?>(null)
    val sasPrompt: StateFlow<PendingSasApproval?> = _sasPrompt

    override fun onCreate() {
        super.onCreate()
        activeInstance = this

        val deviceLabel = "${Build.MANUFACTURER.replaceFirstChar { it.uppercase() }} ${Build.MODEL}"
        identity = AndroidCryptoIdentity.loadOrCreateIdentity(File(filesDir, "security"), deviceLabel)
        database = NexLinkAndroidDatabase(this)
        features = AndroidFeatureHandlers(this, identity.deviceId)

        transport = AndroidTransportEngine(
            context = this,
            identity = identity,
            database = database,
            onEnvelopeReceived = { pcId, env -> handleWindowsEnvelope(pcId, env) },
            onConnectedChanged = { pc ->
                updatePersistentNotification(pc)
                if (pc != null) {
                    pushFullSyncData()
                    scope.launch {
                        NexLinkNotificationListenerService.activeInstance?.pushActiveMediaSessionState()
                    }
                }
            },
            onSasPrompt = { prompt -> _sasPrompt.value = prompt }
        )

        ensureNotificationChannel()
        promoteToForegroundSafely(null)
        transport.start()
        registerCallStateObserver()

        scope.launch {
            while (isActive) {
                delay(30_000)
                if (transport.connectedPc.value != null) {
                    pushDeviceTelemetry()
                }
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_DISCONNECT) {
            transport.disconnectCurrentPc()
        }
        return START_STICKY
    }

    override fun onDestroy() {
        if (activeInstance === this) activeInstance = null
        transport.stop()
        scope.cancel()
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    fun clearSasPrompt() {
        _sasPrompt.value = null
    }

    fun pushDeviceTelemetry() {
        scope.launch {
            val statusJson = features.collectDeviceTelemetryJson()
            transport.sendEnvelope(
                ProtocolEnvelope(
                    type = "device.status",
                    sourceDeviceId = identity.deviceId,
                    payload = statusJson
                )
            )
        }
    }

    fun pushFullSyncData() {
        ensureCallStateObserverRegistered()
        scope.launch {
            val statusJson = features.collectDeviceTelemetryJson()
            transport.sendEnvelope(
                ProtocolEnvelope(
                    type = "device.status",
                    sourceDeviceId = identity.deviceId,
                    payload = statusJson
                )
            )
            val contacts = features.queryContactsJson()
            if (contacts.length() > 0) {
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "contacts.sync.batch",
                        sourceDeviceId = identity.deviceId,
                        payload = JSONObject().put("items", contacts)
                    )
                )
            }
            val callHistory = features.queryCallHistoryJson()
            if (callHistory.length() > 0) {
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "call.history.sync",
                        sourceDeviceId = identity.deviceId,
                        payload = JSONObject().put("items", callHistory)
                    )
                )
            }
            val smsThreads = features.querySmsThreadsJson()
            if (smsThreads.length() > 0) {
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "sms.threads.batch",
                        sourceDeviceId = identity.deviceId,
                        payload = JSONObject().put("items", smsThreads)
                    )
                )
            }
        }
    }

    fun pushNotificationPosted(payload: JSONObject) {
        scope.launch {
            transport.sendEnvelope(
                ProtocolEnvelope(
                    type = "notification.posted",
                    sourceDeviceId = identity.deviceId,
                    payload = payload
                )
            )
        }
    }

    fun pushNotificationRemoved(key: String) {
        scope.launch {
            transport.sendEnvelope(
                ProtocolEnvelope(
                    type = "notification.removed",
                    sourceDeviceId = identity.deviceId,
                    payload = JSONObject().put("notificationKey", key)
                )
            )
        }
    }

    fun pushMediaSessionState(payload: JSONObject) {
        scope.launch {
            transport.sendEnvelope(
                ProtocolEnvelope(
                    type = "media.session.state",
                    sourceDeviceId = identity.deviceId,
                    payload = payload
                )
            )
        }
    }

    fun pushIncomingSms(address: String, body: String, timestampMs: Long) {
        scope.launch {
            val payload = JSONObject().apply {
                put("messageId", "live-$timestampMs")
                put("threadId", address)
                put("deviceId", identity.deviceId)
                put("address", address)
                put("body", body)
                put("timestampUtc", Instant.ofEpochMilli(timestampMs).toString())
                put("isOutgoing", false)
                put("deliveryStatus", "Received")
                put("isRead", false)
            }
            transport.sendEnvelope(
                ProtocolEnvelope(
                    type = "sms.received",
                    sourceDeviceId = identity.deviceId,
                    payload = payload
                )
            )
        }
    }

    fun pushClipboardTextToWindows(text: String) {
        scope.launch {
            val sha = with(AndroidCryptoIdentity) {
                MessageDigest.getInstance("SHA-256")
                    .digest(text.toByteArray(Charsets.UTF_8))
                    .toUpperHex()
            }
            val payload = JSONObject().apply {
                put("id", java.util.UUID.randomUUID().toString())
                put("deviceId", identity.deviceId)
                put("originDeviceName", identity.deviceName)
                put("contentType", "text/plain")
                put("textContent", text)
                put("sha256Hash", sha)
                put("capturedAtUtc", Instant.now().toString())
            }
            transport.sendEnvelope(
                ProtocolEnvelope(
                    type = "clipboard.push",
                    sourceDeviceId = identity.deviceId,
                    payload = payload
                )
            )
        }
    }

    private suspend fun handleWindowsEnvelope(pcId: String, env: ProtocolEnvelope) {
        val p = env.payload ?: JSONObject()
        when (env.type) {
            "device.command" -> {
                val cmdName = p.optString("command")
                if (cmdName == "sync_request") {
                    pushFullSyncData()
                    return
                }
                if (cmdName == "download_file") {
                    val spec = p.optString("argument")
                    val rootCat = spec.substringBefore(':', "Download")
                    val relPath = spec.substringAfter(':', "").trimStart('/', '\\').replace("..", "")
                    val baseDir = when (rootCat) {
                        "Download" -> android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_DOWNLOADS)
                        "DCIM" -> android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_DCIM)
                        "Pictures" -> android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_PICTURES)
                        "Documents" -> android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_DOCUMENTS)
                        "Music" -> android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_MUSIC)
                        "Movies" -> android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_MOVIES)
                        else -> android.os.Environment.getExternalStorageDirectory()
                    }
                    val target = File(baseDir, relPath)
                    if (target.exists() && target.isFile && target.canonicalPath.startsWith(baseDir.canonicalPath)) {
                        transport.offerAndUploadFileToWindows(target)
                    }
                    return
                }
                val res = features.executeDeviceCommand(p)
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "device.command.result",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        correlationId = env.id,
                        payload = res
                    )
                )
                pushDeviceTelemetry()
            }
            "notification.dismiss" -> {
                NexLinkNotificationListenerService.activeInstance?.dismissNotificationFromWindows(
                    p.optString("notificationKey"),
                    p.optBoolean("dismissAll", false)
                )
            }
            "notification.reply" -> {
                val (ok, msg) = NexLinkNotificationListenerService.activeInstance
                    ?.sendQuickReply(p.optString("notificationKey"), p.optString("replyText"))
                    ?: (false to "Notification Listener Service is not enabled.")
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "notification.reply.result",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        correlationId = env.id,
                        payload = JSONObject().put("command", "reply").put("success", ok).put("message", msg)
                    )
                )
            }
            "call.command" -> {
                val action = p.optString("action")
                var handled = false
                if (action == "answer") {
                    NexLinkInCallService.currentCall?.let { it.answer(0); handled = true }
                    if (!handled) {
                        handled = NexLinkNotificationListenerService.activeInstance
                            ?.tryExecuteCallNotificationAction("answer") == true
                    }
                } else if (action == "reject" || action == "end") {
                    NexLinkInCallService.currentCall?.let { it.disconnect(); handled = true }
                    if (!handled) {
                        handled = NexLinkNotificationListenerService.activeInstance
                            ?.tryExecuteCallNotificationAction("reject") == true
                    }
                }
                val res = if (handled) {
                    JSONObject().put("command", action).put("success", true).put("message", "Executed call action.")
                } else {
                    features.executeCallCommand(p)
                }
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "call.command.result",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        correlationId = env.id,
                        payload = res
                    )
                )
            }
            "contacts.sync.request" -> {
                val batch = features.queryContactsJson()
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "contacts.sync.batch",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        payload = JSONObject().put("items", batch)
                    )
                )
            }
            "sms.threads.request" -> {
                val threads = features.querySmsThreadsJson()
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "sms.threads.batch",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        payload = JSONObject().put("items", threads)
                    )
                )
            }
            "sms.messages.request" -> {
                val tid = p.optString("threadId")
                val msgs = features.querySmsMessagesForThreadJson(tid, p.optInt("limit", 100))
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "sms.messages.batch",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        payload = JSONObject().put("threadId", tid).put("items", msgs)
                    )
                )
            }
            "sms.send" -> {
                val res = features.sendSmsMessage(p.optString("address"), p.optString("body"))
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "sms.send.result",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        correlationId = env.id,
                        payload = res
                    )
                )
            }
            "clipboard.push" -> {
                val txt = p.optString("textContent")
                if (txt.isNotEmpty()) {
                    val cb = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                    cb.setPrimaryClip(ClipData.newPlainText("NEXLINK Windows", txt))
                }
            }
            "media.session.command" -> {
                NexLinkNotificationListenerService.activeInstance?.executeMediaSessionCommand(p.optString("command"))
            }
            "fs.list.request" -> {
                val listing = features.listStorageDirectory(
                    p.optString("rootCategory", "InternalShared"),
                    p.optString("relativePath", "")
                )
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "fs.list.response",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        correlationId = env.id,
                        payload = listing
                    )
                )
            }
            "gallery.list.request" -> {
                val items = features.queryRecentGalleryJson(p.optInt("offset", 0), p.optInt("limit", 60))
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "gallery.list.response",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        correlationId = env.id,
                        payload = JSONObject().put("items", items)
                    )
                )
            }
            "gallery.thumbnail.request" -> {
                val mediaId = p.optString("mediaId")
                val b64 = features.loadMediaThumbnailBase64(mediaId, p.optInt("maxDimension", 280))
                transport.sendEnvelope(
                    ProtocolEnvelope(
                        type = "gallery.thumbnail.response",
                        sourceDeviceId = identity.deviceId,
                        targetDeviceId = pcId,
                        correlationId = env.id,
                        payload = JSONObject().put("mediaId", mediaId).put("jpegBase64", b64)
                    )
                )
            }
            "gallery.download.request" -> {
                val mediaId = p.optString("mediaId")
                val numericId = mediaId.removePrefix("img:").toLongOrNull() ?: return
                val uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, numericId)
                val tempOut = File(cacheDir, "export_$numericId.jpg")
                contentResolver.openInputStream(uri)?.use { input ->
                    FileOutputStream(tempOut).use { out -> input.copyTo(out) }
                }
                transport.offerAndUploadFileToWindows(tempOut, "image/jpeg")
            }
        }
    }

    @Volatile
    private var callObserverRegistered = false
    @Volatile
    private var lastKnownCallNumber: String = ""

    private fun registerCallStateObserver() {
        ensureCallStateObserverRegistered()
    }

    fun ensureCallStateObserverRegistered() {
        if (callObserverRegistered) return
        if (!AndroidCompatibilityLayer.hasPermission(this, android.Manifest.permission.READ_PHONE_STATE)) return
        android.os.Handler(android.os.Looper.getMainLooper()).post {
            if (callObserverRegistered) return@post
            val tm = getSystemService(Context.TELEPHONY_SERVICE) as? TelephonyManager ?: return@post
            try {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                    tm.registerTelephonyCallback(
                        mainExecutor,
                        object : TelephonyCallback(), TelephonyCallback.CallStateListener {
                            override fun onCallStateChanged(state: Int) {
                                emitCallState(state, lastKnownCallNumber)
                            }
                        }
                    )
                } else {
                    @Suppress("DEPRECATION")
                    tm.listen(
                        object : PhoneStateListener() {
                            @Deprecated("Deprecated in Java")
                            override fun onCallStateChanged(state: Int, phoneNumber: String?) {
                                if (!phoneNumber.isNullOrBlank()) {
                                    lastKnownCallNumber = phoneNumber
                                }
                                emitCallState(state, lastKnownCallNumber)
                            }
                        },
                        PhoneStateListener.LISTEN_CALL_STATE
                    )
                }
                callObserverRegistered = true
            } catch (_: SecurityException) {
            }
        }
    }

    fun onPhoneCallBroadcast(stateStr: String?, phoneNumber: String?) {
        if (!phoneNumber.isNullOrBlank()) {
            lastKnownCallNumber = phoneNumber
        }
        when (stateStr) {
            "OUTGOING" -> emitCallState(TelephonyManager.CALL_STATE_OFFHOOK, lastKnownCallNumber, isOutgoing = true)
            TelephonyManager.EXTRA_STATE_RINGING -> emitCallState(TelephonyManager.CALL_STATE_RINGING, lastKnownCallNumber, isOutgoing = false)
            TelephonyManager.EXTRA_STATE_OFFHOOK -> emitCallState(TelephonyManager.CALL_STATE_OFFHOOK, lastKnownCallNumber, isOutgoing = false)
            TelephonyManager.EXTRA_STATE_IDLE -> {
                emitCallState(TelephonyManager.CALL_STATE_IDLE, lastKnownCallNumber, isOutgoing = false)
                lastKnownCallNumber = ""
            }
        }
    }

    private fun emitCallState(telephonyState: Int, number: String, isOutgoing: Boolean = false) {
        val stateName = when (telephonyState) {
            TelephonyManager.CALL_STATE_RINGING -> "IncomingRinging"
            TelephonyManager.CALL_STATE_OFFHOOK -> if (isOutgoing) "OutgoingDialing" else "Active"
            else -> "Idle"
        }
        scope.launch {
            val resolvedName = if (number.isNotBlank()) features.lookupContactNameByNumber(number) else "Cellular Call"
            val caps = AndroidCompatibilityLayer.probeCapabilities(this@NexLinkConnectionService)
            val payload = JSONObject().apply {
                put("callId", "cell-call")
                put("deviceId", identity.deviceId)
                put("state", stateName)
                put("direction", if (isOutgoing) "Outgoing" else "Incoming")
                put("phoneNumber", number)
                put("contactName", resolvedName.ifBlank { number.ifBlank { "Cellular Call" } })
                put("canAnswer", true)
                put("canReject", true)
                put("canEnd", true)
                put("canMute", true)
                put(
                    "audioTier",
                    if (caps.supportsBluetoothHfpAudio) "FullTwoWayBluetoothHfp" else "CallControlOnly"
                )
            }
            transport.sendEnvelope(
                ProtocolEnvelope(type = "call.state", sourceDeviceId = identity.deviceId, payload = payload)
            )
        }
    }

    private fun ensureNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val nm = getSystemService(NotificationManager::class.java)
            val channel = NotificationChannel(
                CHANNEL_ID,
                "PhoneBridge Encrypted Link",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "Maintains secure real-time bridge with your Windows PC"
                setShowBadge(false)
            }
            nm.createNotificationChannel(channel)
        }
    }

    private fun buildStatusNotification(connectedPc: TrustedPcRecord?): Notification {
        val openAppIntent = PendingIntent.getActivity(
            this,
            100,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val sendClipIntent = PendingIntent.getActivity(
            this,
            101,
            Intent(this, ClipboardSyncTrampolineActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val disconnectIntent = PendingIntent.getService(
            this,
            102,
            Intent(this, NexLinkConnectionService::class.java).setAction(ACTION_DISCONNECT),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val builder = NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(com.nexlink.companion.R.drawable.ic_stat_phonebridge)
            .setContentTitle(if (connectedPc != null) "Connected to ${connectedPc.deviceName}" else "PhoneBridge Ready")
            .setContentText(
                if (connectedPc != null) "TLS 1.3 encrypted bridge active (${connectedPc.lastHost})"
                else "Listening for trusted Windows PCs on local network"
            )
            .setOngoing(true)
            .setContentIntent(openAppIntent)

        if (connectedPc != null) {
            builder.addAction(0, "Send Clipboard", sendClipIntent)
            builder.addAction(0, "Disconnect", disconnectIntent)
        }

        return builder.build()
    }

    private fun promoteToForegroundSafely(connectedPc: TrustedPcRecord?) {
        val notif = buildStatusNotification(connectedPc)
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                startForeground(NOTIFICATION_ID, notif, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
            } else {
                startForeground(NOTIFICATION_ID, notif)
            }
        } catch (_: Exception) {
            // Graceful fallback if started while background restrictions apply prior to runtime Bluetooth grant
        }
    }

    private fun updatePersistentNotification(connectedPc: TrustedPcRecord?) {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
        nm.notify(NOTIFICATION_ID, buildStatusNotification(connectedPc))
    }
}
