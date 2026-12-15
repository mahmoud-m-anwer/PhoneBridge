package com.nexlink.companion.service

import android.app.Notification
import android.app.PendingIntent
import android.app.RemoteInput
import android.content.ComponentName
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.drawable.BitmapDrawable
import android.graphics.drawable.Drawable
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.time.Instant
import java.util.concurrent.ConcurrentHashMap

class NexLinkNotificationListenerService : NotificationListenerService() {

    companion object {
        @Volatile
        var activeInstance: NexLinkNotificationListenerService? = null
    }

    private val replyActions = ConcurrentHashMap<String, Pair<PendingIntent, RemoteInput>>()
    private val callActions = ConcurrentHashMap<String, PendingIntent>() // "answer" / "reject"
    private val iconCache = ConcurrentHashMap<String, String>()

    override fun onListenerConnected() {
        super.onListenerConnected()
        activeInstance = this
        pushActiveMediaSessionState()
    }

    override fun onListenerDisconnected() {
        if (activeInstance === this) activeInstance = null
        super.onListenerDisconnected()
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        val item = sbn ?: return
        if (item.packageName == packageName) return
        val connSvc = NexLinkConnectionService.activeInstance ?: return
        if (connSvc.database.isPackageMuted(item.packageName)) return

        val notif = item.notification ?: return
        val extras = notif.extras ?: Bundle()
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString() ?: ""
        val text = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString() ?: ""
        val bigText = extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString()

        if (title.isBlank() && text.isBlank()) return

        // Inspect actions for RemoteInput Quick Reply & Incoming Call Answer/Reject
        var supportsReply = false
        var replyLabel = "Reply"
        val actionJsonArr = JSONArray()

        notif.actions?.forEachIndexed { index, action ->
            val label = action.title?.toString() ?: "Action"
            actionJsonArr.put(
                JSONObject().apply {
                    put("id", "$index")
                    put("label", label)
                }
            )

            val remoteInputs = action.remoteInputs
            if (!remoteInputs.isNullOrEmpty() && action.actionIntent != null) {
                supportsReply = true
                replyLabel = label
                replyActions[item.key] = action.actionIntent to remoteInputs.first()
            }

            val isCallNotif = notif.category == Notification.CATEGORY_CALL ||
                item.packageName.contains("incallui", ignoreCase = true) ||
                item.packageName.contains("dialer", ignoreCase = true) ||
                item.packageName.contains("telecom", ignoreCase = true)

            if (isCallNotif && action.actionIntent != null) {
                val lower = label.lowercase(java.util.Locale.ROOT)
                if (lower.contains("answer") || lower.contains("accept") ||
                    lower.contains("رد") || lower.contains("قبول") || lower.contains("إجابة")
                ) {
                    callActions["answer"] = action.actionIntent
                } else if (lower.contains("decline") || lower.contains("reject") || lower.contains("hang") || lower.contains("end") ||
                    lower.contains("رفض") || lower.contains("إنهاء") || lower.contains("انهاء") || lower.contains("إغلاق") || lower.contains("قطع")
                ) {
                    callActions["reject"] = action.actionIntent
                }
            }
        }

        val appName = try {
            val ai = packageManager.getApplicationInfo(item.packageName, 0)
            packageManager.getApplicationLabel(ai).toString()
        } catch (_: Exception) {
            item.packageName
        }

        val appIconB64 = iconCache.getOrPut(item.packageName) {
            extractCompactAppIconBase64(item.packageName) ?: ""
        }.takeIf { it.isNotEmpty() }

        val payload = JSONObject().apply {
            put("notificationKey", item.key)
            put("deviceId", connSvc.identity.deviceId)
            put("packageName", item.packageName)
            put("appName", appName)
            if (appIconB64 != null) put("appIconBase64", appIconB64)
            put("title", title)
            put("content", text)
            if (!bigText.isNullOrBlank()) put("bigText", bigText)
            put("category", notif.category ?: "general")
            put("groupKey", item.groupKey ?: item.packageName)
            put("timestampUtc", Instant.ofEpochMilli(item.postTime).toString())
            put("isClearable", item.isClearable)
            put("isSensitive", notif.visibility == Notification.VISIBILITY_SECRET)
            put("supportsReply", supportsReply)
            put("replyLabel", replyLabel)
            put("actions", actionJsonArr)
        }

        connSvc.pushNotificationPosted(payload)
        pushActiveMediaSessionState()
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        val item = sbn ?: return
        replyActions.remove(item.key)
        NexLinkConnectionService.activeInstance?.pushNotificationRemoved(item.key)
    }

    fun dismissNotificationFromWindows(key: String?, dismissAll: Boolean) {
        try {
            if (dismissAll) {
                cancelAllNotifications()
            } else if (!key.isNullOrBlank()) {
                cancelNotification(key)
            }
        } catch (_: Exception) {
        }
    }

    fun sendQuickReply(notificationKey: String, replyText: String): Pair<Boolean, String> {
        val pair = replyActions[notificationKey]
            ?: return false to "Source notification no longer exposes an active RemoteInput action."
        return try {
            val (pendingIntent, remoteInput) = pair
            val fillInIntent = Intent()
            val bundle = Bundle().apply {
                putCharSequence(remoteInput.resultKey, replyText)
            }
            RemoteInput.addResultsToIntent(arrayOf(remoteInput), fillInIntent, bundle)
            pendingIntent.send(this, 0, fillInIntent)
            true to "Reply delivered to application."
        } catch (e: Exception) {
            false to (e.message ?: "Quick reply execution failed.")
        }
    }

    fun tryExecuteCallNotificationAction(kind: String): Boolean {
        val pi = callActions[kind] ?: return false
        return try {
            pi.send()
            true
        } catch (_: Exception) {
            false
        }
    }

    fun pushActiveMediaSessionState() {
        val connSvc = NexLinkConnectionService.activeInstance ?: return
        try {
            val msm = getSystemService(MEDIA_SESSION_SERVICE) as? MediaSessionManager ?: return
            val controllers = msm.getActiveSessions(ComponentName(this, NexLinkNotificationListenerService::class.java))
            val active = controllers.firstOrNull() ?: return
            val meta = active.metadata
            val pb = active.playbackState
            val json = JSONObject().apply {
                put("packageName", active.packageName)
                put("appName", active.packageName.substringAfterLast('.').replaceFirstChar { it.uppercase() })
                put("title", meta?.getString(MediaMetadata.METADATA_KEY_TITLE) ?: "Active Stream")
                put("artist", meta?.getString(MediaMetadata.METADATA_KEY_ARTIST) ?: "")
                put("album", meta?.getString(MediaMetadata.METADATA_KEY_ALBUM) ?: "")
                put("isPlaying", pb?.state == PlaybackState.STATE_PLAYING)
                put("positionMs", pb?.position ?: 0L)
                put("durationMs", meta?.getLong(MediaMetadata.METADATA_KEY_DURATION) ?: 0L)
            }
            connSvc.pushMediaSessionState(json)
        } catch (_: Exception) {
        }
    }

    fun executeMediaSessionCommand(action: String): Boolean {
        return try {
            val msm = getSystemService(MEDIA_SESSION_SERVICE) as? MediaSessionManager ?: return false
            val active: MediaController = msm.getActiveSessions(
                ComponentName(this, NexLinkNotificationListenerService::class.java)
            ).firstOrNull() ?: return false

            when (action) {
                "play" -> active.transportControls.play()
                "pause" -> active.transportControls.pause()
                "play_pause" -> {
                    if (active.playbackState?.state == PlaybackState.STATE_PLAYING)
                        active.transportControls.pause()
                    else
                        active.transportControls.play()
                }
                "next" -> active.transportControls.skipToNext()
                "previous" -> active.transportControls.skipToPrevious()
                else -> return false
            }
            pushActiveMediaSessionState()
            true
        } catch (_: Exception) {
            false
        }
    }

    private fun extractCompactAppIconBase64(pkg: String): String? {
        return try {
            val drawable: Drawable = packageManager.getApplicationIcon(pkg)
            val bmp: Bitmap = if (drawable is BitmapDrawable && drawable.bitmap != null) {
                Bitmap.createScaledBitmap(drawable.bitmap, 48, 48, true)
            } else {
                val created = Bitmap.createBitmap(48, 48, Bitmap.Config.ARGB_8888)
                val canvas = Canvas(created)
                drawable.setBounds(0, 0, 48, 48)
                drawable.draw(canvas)
                created
            }
            val baos = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.PNG, 90, baos)
            Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
        } catch (_: Exception) {
            null
        }
    }
}
