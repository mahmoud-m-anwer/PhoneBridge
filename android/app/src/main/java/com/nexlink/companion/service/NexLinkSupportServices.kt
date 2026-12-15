package com.nexlink.companion.service

import android.app.Activity
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import android.telecom.Call
import android.telecom.InCallService
import android.widget.Toast

class NexLinkInCallService : InCallService() {
    companion object {
        @Volatile
        var currentCall: Call? = null
    }

    override fun onCallAdded(call: Call) {
        super.onCallAdded(call)
        currentCall = call
    }

    override fun onCallRemoved(call: Call) {
        if (currentCall === call) currentCall = null
        super.onCallRemoved(call)
    }
}

class NexLinkClipboardTileService : TileService() {
    override fun onStartListening() {
        super.onStartListening()
        qsTile?.apply {
            val connected = NexLinkConnectionService.activeInstance?.transport?.connectedPc?.value != null
            state = if (connected) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
            subtitle = if (connected) "Connected" else "Offline"
            updateTile()
        }
    }

    override fun onClick() {
        super.onClick()
        val intent = Intent(this, ClipboardSyncTrampolineActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startActivityAndCollapse(
                android.app.PendingIntent.getActivity(
                    this,
                    901,
                    intent,
                    android.app.PendingIntent.FLAG_UPDATE_CURRENT or android.app.PendingIntent.FLAG_IMMUTABLE
                )
            )
        } else {
            @Suppress("DEPRECATION")
            startActivityAndCollapse(intent)
        }
    }
}

class ClipboardSyncTrampolineActivity : Activity() {
    private var synced = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus && !synced) {
            synced = true
            val cm = getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
            val text = cm?.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(this)?.toString()
            if (!text.isNullOrEmpty()) {
                NexLinkConnectionService.activeInstance?.pushClipboardTextToWindows(text)
                Toast.makeText(applicationContext, "PhoneBridge: Clipboard sent to Windows", Toast.LENGTH_SHORT).show()
            } else {
                Toast.makeText(applicationContext, "PhoneBridge: Clipboard is empty", Toast.LENGTH_SHORT).show()
            }
            finish()
        }
    }
}
