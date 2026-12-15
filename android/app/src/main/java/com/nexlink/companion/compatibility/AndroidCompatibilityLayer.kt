package com.nexlink.companion.compatibility

import android.Manifest
import android.app.NotificationManager
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.core.content.ContextCompat

data class OemGuidance(
    val manufacturerGroup: String,
    val skinName: String,
    val batteryInstructions: String,
    val mirroringExtraNote: String?
)

data class RuntimeCapabilitySnapshot(
    val supportsNotifications: Boolean,
    val supportsNotificationReply: Boolean,
    val supportsNotificationDismiss: Boolean,
    val supportsSmsRead: Boolean,
    val supportsSmsSend: Boolean,
    val supportsContacts: Boolean,
    val supportsCallDetection: Boolean,
    val supportsCallAnswer: Boolean,
    val supportsCallReject: Boolean,
    val supportsCallDial: Boolean,
    val supportsBluetoothHfpAudio: Boolean,
    val supportsFileTransfer: Boolean,
    val supportsPhotoGallery: Boolean,
    val supportsClipboardWrite: Boolean,
    val supportsClipboardBackgroundRead: Boolean,
    val supportsMediaControl: Boolean,
    val supportsDndControl: Boolean,
    val supportsRingPhone: Boolean,
    val supportsAppLaunch: Boolean,
    val supportsUsbMirroring: Boolean,
    val supportsWirelessMirroring: Boolean
)

object AndroidCompatibilityLayer {

    fun isAndroid8OrAbove(): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
    fun isAndroid10OrAbove(): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
    fun isAndroid11OrAbove(): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R
    fun isAndroid12OrAbove(): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.S
    fun isAndroid13OrAbove(): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
    fun isAndroid14OrAbove(): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE

    fun hasPermission(context: Context, permission: String): Boolean =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    fun isNotificationListenerEnabled(context: Context): Boolean {
        val enabled = Settings.Secure.getString(context.contentResolver, "enabled_notification_listeners") ?: return false
        return enabled.contains(context.packageName)
    }

    fun isIgnoringBatteryOptimizations(context: Context): Boolean {
        val pm = context.getSystemService(Context.POWER_SERVICE) as? PowerManager ?: return false
        return pm.isIgnoringBatteryOptimizations(context.packageName)
    }

    fun isDndPolicyGranted(context: Context): Boolean {
        val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return false
        return nm.isNotificationPolicyAccessGranted
    }

    fun hasPhotoGalleryPermission(context: Context): Boolean {
        return when {
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE ->
                hasPermission(context, Manifest.permission.READ_MEDIA_IMAGES) ||
                    hasPermission(context, Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU ->
                hasPermission(context, Manifest.permission.READ_MEDIA_IMAGES)
            else ->
                hasPermission(context, Manifest.permission.READ_EXTERNAL_STORAGE)
        }
    }

    fun hasBluetoothConnectPermission(context: Context): Boolean {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            hasPermission(context, Manifest.permission.BLUETOOTH_CONNECT)
        } else {
            true
        }
    }

    fun isBluetoothHfpConnected(context: Context): Boolean {
        if (!hasBluetoothConnectPermission(context)) return false
        return try {
            val bm = context.getSystemService(Context.BLUETOOTH_SERVICE) as? BluetoothManager
            val adapter: BluetoothAdapter? = bm?.adapter
            adapter != null &&
                adapter.isEnabled &&
                adapter.getProfileConnectionState(BluetoothProfile.HEADSET) == BluetoothAdapter.STATE_CONNECTED
        } catch (_: SecurityException) {
            false
        }
    }

    fun probeCapabilities(context: Context): RuntimeCapabilitySnapshot {
        val nlsGranted = isNotificationListenerEnabled(context)
        val hasPhoneState = hasPermission(context, Manifest.permission.READ_PHONE_STATE)
        val hasAnswerCalls = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O &&
            hasPermission(context, Manifest.permission.ANSWER_PHONE_CALLS)

        return RuntimeCapabilitySnapshot(
            supportsNotifications = nlsGranted,
            supportsNotificationReply = nlsGranted,
            supportsNotificationDismiss = nlsGranted,
            supportsSmsRead = hasPermission(context, Manifest.permission.READ_SMS),
            supportsSmsSend = hasPermission(context, Manifest.permission.SEND_SMS),
            supportsContacts = hasPermission(context, Manifest.permission.READ_CONTACTS),
            supportsCallDetection = hasPhoneState || nlsGranted,
            supportsCallAnswer = hasAnswerCalls || nlsGranted,
            supportsCallReject = nlsGranted, // Notification action / InCallService role
            supportsCallDial = hasPermission(context, Manifest.permission.CALL_PHONE),
            supportsBluetoothHfpAudio = isBluetoothHfpConnected(context),
            supportsFileTransfer = true,
            supportsPhotoGallery = hasPhotoGalleryPermission(context),
            supportsClipboardWrite = true,
            supportsClipboardBackgroundRead = Build.VERSION.SDK_INT < Build.VERSION_CODES.Q,
            supportsMediaControl = nlsGranted,
            supportsDndControl = isDndPolicyGranted(context),
            supportsRingPhone = true,
            supportsAppLaunch = true,
            supportsUsbMirroring = true,
            supportsWirelessMirroring = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R
        )
    }

    fun detectOemGuidance(manufacturerRaw: String = Build.MANUFACTURER): OemGuidance {
        val m = manufacturerRaw.lowercase()
        return when {
            m.contains("xiaomi") || m.contains("redmi") || m.contains("poco") -> OemGuidance(
                manufacturerGroup = "Xiaomi / Redmi / POCO",
                skinName = "MIUI / HyperOS",
                batteryInstructions = "Enable 'Autostart' in App Info and set Battery Saver to 'No restrictions' so MIUI/HyperOS keeps the encrypted link active.",
                mirroringExtraNote = "For mouse/keyboard control in Screen Mirroring, also enable 'USB debugging (Security settings)' inside Developer Options."
            )
            m.contains("samsung") -> OemGuidance(
                manufacturerGroup = "Samsung",
                skinName = "One UI",
                batteryInstructions = "Open App Info -> Battery -> select 'Unrestricted', and ensure PhoneBridge is excluded from One UI 'Deep sleeping apps'.",
                mirroringExtraNote = null
            )
            m.contains("oppo") || m.contains("realme") || m.contains("oneplus") -> OemGuidance(
                manufacturerGroup = "OPPO / Realme / OnePlus",
                skinName = "ColorOS / Realme UI / OxygenOS",
                batteryInstructions = "Open App Info -> Battery usage -> enable 'Allow background activity' and 'Allow auto-launch'.",
                mirroringExtraNote = "On ColorOS/Realme UI, enable 'Disable permission monitoring' at the bottom of Developer Options for touch input in Screen Mirroring."
            )
            m.contains("huawei") || m.contains("honor") -> OemGuidance(
                manufacturerGroup = "Huawei / Honor",
                skinName = "EMUI / HarmonyOS",
                batteryInstructions = "Go to Settings -> Battery -> App launch -> turn OFF 'Manage automatically' for PhoneBridge and allow Auto-launch + Run in background.",
                mirroringExtraNote = "PhoneBridge operates 100% independently of Google Play Services (GMS)."
            )
            m.contains("motorola") -> OemGuidance(
                manufacturerGroup = "Motorola",
                skinName = "Hello UI / My UX",
                batteryInstructions = "Open App Info -> App battery usage -> set to 'Unrestricted'.",
                mirroringExtraNote = null
            )
            else -> OemGuidance(
                manufacturerGroup = manufacturerRaw.replaceFirstChar { it.uppercase() },
                skinName = "Android ${Build.VERSION.RELEASE}",
                batteryInstructions = "Set App Battery Usage to 'Unrestricted' to maintain instant notifications while your screen is off." +
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU)
                        " On Android 13+, if sideloaded via APK, tap the 3-dot menu in App Info -> 'Allow restricted settings' before enabling Notification Access."
                    else "",
                mirroringExtraNote = null
            )
        }
    }
}
