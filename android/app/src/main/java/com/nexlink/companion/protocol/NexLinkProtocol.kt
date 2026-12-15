package com.nexlink.companion.protocol

import com.nexlink.companion.compatibility.RuntimeCapabilitySnapshot
import org.json.JSONArray
import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.io.InputStream
import java.io.OutputStream
import java.nio.charset.StandardCharsets
import java.util.UUID

object ProtocolConstants {
    const val DISCOVERY_SCHEMA = "nexlink.discovery.v1"
    const val QR_PAIRING_SCHEMA = "nexlink.pair.v1"
    const val MULTICAST_ADDRESS = "239.255.77.88"
    const val DISCOVERY_UDP_PORT = 45990
    const val CONTROL_TLS_PORT = 45991
    const val TRANSFER_TLS_PORT = 45992
    const val RFCOMM_UUID = "8e6f4a20-7b3c-4d9a-9c1a-5f2e8d10b401"
    const val MAX_CONTROL_FRAME_BYTES = 8 * 1024 * 1024
    const val STREAM_CHUNK_BYTES = 128 * 1024
}

data class ProtocolEnvelope(
    val id: String = UUID.randomUUID().toString().replace("-", ""),
    val type: String,
    val timestamp: Long = System.currentTimeMillis(),
    val sourceDeviceId: String,
    val targetDeviceId: String? = null,
    val correlationId: String? = null,
    val payload: JSONObject? = null
) {
    fun toJsonBytes(): ByteArray {
        val root = JSONObject()
        root.put("id", id)
        root.put("type", type)
        root.put("timestamp", timestamp)
        root.put("sourceDeviceId", sourceDeviceId)
        if (targetDeviceId != null) root.put("targetDeviceId", targetDeviceId)
        if (correlationId != null) root.put("correlationId", correlationId)
        if (payload != null) root.put("payload", payload)
        return root.toString().toByteArray(StandardCharsets.UTF_8)
    }

    companion object {
        fun fromJsonBytes(bytes: ByteArray): ProtocolEnvelope {
            val root = JSONObject(String(bytes, StandardCharsets.UTF_8))
            return ProtocolEnvelope(
                id = root.optString("id", UUID.randomUUID().toString()),
                type = root.getString("type"),
                timestamp = root.optLong("timestamp", System.currentTimeMillis()),
                sourceDeviceId = root.optString("sourceDeviceId", ""),
                targetDeviceId = root.optString("targetDeviceId").takeIf { it.isNotEmpty() },
                correlationId = root.optString("correlationId").takeIf { it.isNotEmpty() },
                payload = root.optJSONObject("payload")
            )
        }
    }
}

object LengthPrefixedFrameIo {
    fun writeEnvelope(output: OutputStream, envelope: ProtocolEnvelope) {
        writeRawFrame(output, envelope.toJsonBytes())
    }

    fun writeJson(output: OutputStream, obj: JSONObject) {
        writeRawFrame(output, obj.toString().toByteArray(StandardCharsets.UTF_8))
    }

    @Synchronized
    fun writeRawFrame(output: OutputStream, bytes: ByteArray) {
        require(bytes.isNotEmpty() && bytes.size <= ProtocolConstants.MAX_CONTROL_FRAME_BYTES) {
            "Frame size ${bytes.size} out of bounds"
        }
        val dos = DataOutputStream(output)
        dos.writeInt(bytes.size)
        dos.write(bytes)
        dos.flush()
    }

    fun readEnvelope(input: InputStream): ProtocolEnvelope? {
        val raw = readRawFrame(input) ?: return null
        return ProtocolEnvelope.fromJsonBytes(raw)
    }

    fun readJson(input: InputStream): JSONObject? {
        val raw = readRawFrame(input) ?: return null
        return JSONObject(String(raw, StandardCharsets.UTF_8))
    }

    fun readRawFrame(input: InputStream): ByteArray? {
        val dis = DataInputStream(input)
        val firstByte = input.read()
        if (firstByte == -1) return null
        val b2 = dis.readUnsignedByte()
        val b3 = dis.readUnsignedByte()
        val b4 = dis.readUnsignedByte()
        val length = (firstByte shl 24) or (b2 shl 16) or (b3 shl 8) or b4
        if (length <= 0 || length > ProtocolConstants.MAX_CONTROL_FRAME_BYTES) {
            throw EOFException("Invalid frame length: $length")
        }
        val payload = ByteArray(length)
        dis.readFully(payload)
        return payload
    }
}

fun RuntimeCapabilitySnapshot.toJson(): JSONObject = JSONObject().apply {
    put("supportsNotifications", supportsNotifications)
    put("supportsNotificationReply", supportsNotificationReply)
    put("supportsNotificationDismiss", supportsNotificationDismiss)
    put("supportsSmsRead", supportsSmsRead)
    put("supportsSmsSend", supportsSmsSend)
    put("supportsContacts", supportsContacts)
    put("supportsCallDetection", supportsCallDetection)
    put("supportsCallAnswer", supportsCallAnswer)
    put("supportsCallReject", supportsCallReject)
    put("supportsCallDial", supportsCallDial)
    put("supportsBluetoothHfpAudio", supportsBluetoothHfpAudio)
    put("supportsFileTransfer", supportsFileTransfer)
    put("supportsPhotoGallery", supportsPhotoGallery)
    put("supportsClipboardWrite", supportsClipboardWrite)
    put("supportsClipboardBackgroundRead", supportsClipboardBackgroundRead)
    put("supportsMediaControl", supportsMediaControl)
    put("supportsDndControl", supportsDndControl)
    put("supportsRingPhone", supportsRingPhone)
    put("supportsAppLaunch", supportsAppLaunch)
    put("supportsUsbMirroring", supportsUsbMirroring)
    put("supportsWirelessMirroring", supportsWirelessMirroring)
}

data class ParsedQrPayload(
    val deviceId: String,
    val deviceName: String,
    val endpoints: List<String>,
    val certFp: String,
    val token: String,
    val exp: Long
) {
    companion object {
        fun parse(rawJson: String): ParsedQrPayload? {
            return try {
                val obj = JSONObject(rawJson)
                if (obj.optString("proto") != ProtocolConstants.QR_PAIRING_SCHEMA) return null
                val arr: JSONArray = obj.optJSONArray("endpoints") ?: JSONArray()
                val eps = buildList {
                    for (i in 0 until arr.length()) add(arr.getString(i))
                }
                ParsedQrPayload(
                    deviceId = obj.getString("deviceId"),
                    deviceName = obj.getString("deviceName"),
                    endpoints = eps,
                    certFp = obj.getString("certFp"),
                    token = obj.getString("token"),
                    exp = obj.getLong("exp")
                )
            } catch (_: Exception) {
                null
            }
        }
    }
}
