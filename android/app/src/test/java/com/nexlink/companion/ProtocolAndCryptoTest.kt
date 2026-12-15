package com.nexlink.companion

import com.nexlink.companion.protocol.LengthPrefixedFrameIo
import com.nexlink.companion.protocol.ParsedQrPayload
import com.nexlink.companion.protocol.ProtocolConstants
import com.nexlink.companion.protocol.ProtocolEnvelope
import com.nexlink.companion.security.AndroidCryptoIdentity
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.nio.file.Files

class ProtocolAndCryptoTest {

    @Test
    fun certificateGeneration_AndCrossPlatformSasCompatibility() {
        val tempDir = Files.createTempDirectory("nexlink_android_test").toFile()
        try {
            val id1 = AndroidCryptoIdentity.loadOrCreateIdentity(tempDir, "Pixel 8 Pro")
            val id2 = AndroidCryptoIdentity.loadOrCreateIdentity(tempDir, "Pixel 8 Pro")

            assertEquals(id1.deviceId, id2.deviceId)
            assertEquals(id1.certFingerprint, id2.certFingerprint)
            assertEquals(64, id1.certFingerprint.length)

            val sasA = AndroidCryptoIdentity.computeSixDigitSas("AABB", "CCDD", "n1", "n2")
            val sasB = AndroidCryptoIdentity.computeSixDigitSas("ccdd", "aabb", "n1", "n2")
            assertEquals(6, sasA.length)
            assertEquals(sasA, sasB)

            val proof = AndroidCryptoIdentity.computeQrTokenProof("tok123", id1.certFingerprint, "SERVERFP")
            assertEquals(64, proof.length)
        } finally {
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun lengthPrefixedEnvelope_RoundTripsCleanly() {
        val payload = JSONObject().apply {
            put("title", "Incoming Message")
            put("supportsReply", true)
        }
        val env = ProtocolEnvelope(
            type = "notification.posted",
            sourceDeviceId = "android-uuid-1",
            targetDeviceId = "win-uuid-2",
            payload = payload
        )

        val baos = ByteArrayOutputStream()
        LengthPrefixedFrameIo.writeEnvelope(baos, env)

        val decoded = LengthPrefixedFrameIo.readEnvelope(ByteArrayInputStream(baos.toByteArray()))
        assertNotNull(decoded)
        assertEquals("notification.posted", decoded!!.type)
        assertEquals("Incoming Message", decoded.payload!!.getString("title"))
        assertTrue(decoded.payload!!.getBoolean("supportsReply"))
    }

    @Test
    fun qrPayloadParser_ParsesValidPayload() {
        val qrJson = JSONObject().apply {
            put("proto", ProtocolConstants.QR_PAIRING_SCHEMA)
            put("deviceId", "pc-1")
            put("deviceName", "DESKTOP-STUDIO")
            put("endpoints", JSONArray(listOf("192.168.1.25:45991")))
            put("certFp", "0123456789ABCDEF")
            put("token", "secret-token")
            put("exp", 1890000000L)
        }.toString()

        val parsed = ParsedQrPayload.parse(qrJson)
        assertNotNull(parsed)
        assertEquals("DESKTOP-STUDIO", parsed!!.deviceName)
        assertEquals("192.168.1.25:45991", parsed.endpoints.first())
    }

    @Test
    fun arabicLocale_AlwaysProducesAsciiDigitsAndMatchingHmac() {
        val originalLocale = java.util.Locale.getDefault()
        try {
            // Simulate Arabic (Egypt) locale with Eastern Arabic-Indic digits (٠١٢٣٤٥٦٧٨٩)
            java.util.Locale.setDefault(java.util.Locale.forLanguageTag("ar-EG-u-nu-arab"))

            val sas = AndroidCryptoIdentity.computeSixDigitSas(
                "0123456789ABCDEF",
                "FEDCBA9876543210",
                "nonceClient1",
                "nonceServer1"
            )
            assertEquals(6, sas.length)
            assertTrue("SAS must contain strictly ASCII 0-9 digits, got: $sas", sas.all { it in '0'..'9' })

            val hmac = AndroidCryptoIdentity.computeSasConfirmationHmac(
                sas,
                "0123456789abcdef",
                "fedcba9876543210"
            )
            assertEquals(64, hmac.length)
            assertTrue("HMAC must contain strictly uppercase ASCII hex, got: $hmac", hmac.all { it in '0'..'9' || it in 'A'..'F' })
        } finally {
            java.util.Locale.setDefault(originalLocale)
        }
    }
}
