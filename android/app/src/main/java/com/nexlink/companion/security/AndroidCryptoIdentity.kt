package com.nexlink.companion.security

import org.bouncycastle.asn1.x500.X500Name
import org.bouncycastle.asn1.x509.BasicConstraints
import org.bouncycastle.asn1.x509.ExtendedKeyUsage
import org.bouncycastle.asn1.x509.Extension
import org.bouncycastle.asn1.x509.GeneralName
import org.bouncycastle.asn1.x509.GeneralNames
import org.bouncycastle.asn1.x509.KeyPurposeId
import org.bouncycastle.asn1.x509.KeyUsage
import org.bouncycastle.cert.jcajce.JcaX509CertificateConverter
import org.bouncycastle.cert.jcajce.JcaX509v3CertificateBuilder
import org.bouncycastle.jce.provider.BouncyCastleProvider
import org.bouncycastle.operator.jcajce.JcaContentSignerBuilder
import java.io.File
import java.math.BigInteger
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.StandardCharsets
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.Security
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.util.Base64
import java.util.Date
import java.util.UUID
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager

data class AndroidLocalIdentity(
    val deviceId: String,
    val deviceName: String,
    val privateKey: PrivateKey,
    val certificate: X509Certificate,
    val certFingerprint: String
)

object AndroidCryptoIdentity {
    private val secureRandom = SecureRandom()

    init {
        if (Security.getProvider(BouncyCastleProvider.PROVIDER_NAME) == null) {
            Security.addProvider(BouncyCastleProvider())
        }
    }

    fun loadOrCreateIdentity(storageDir: File, defaultDeviceName: String): AndroidLocalIdentity {
        storageDir.mkdirs()
        val ksFile = File(storageDir, "nexlink_identity.p12")
        val idFile = File(storageDir, "device_id.txt")
        val passFile = File(storageDir, "ks_secret.bin")

        val ksPassword: CharArray = if (passFile.exists()) {
            String(passFile.readBytes(), StandardCharsets.UTF_8).toCharArray()
        } else {
            val generated = generateSecureNonce(24)
            passFile.writeBytes(generated.toByteArray(StandardCharsets.UTF_8))
            generated.toCharArray()
        }

        if (ksFile.exists() && idFile.exists()) {
            try {
                val deviceId = idFile.readText().trim()
                val ks = KeyStore.getInstance("PKCS12")
                ksFile.inputStream().use { ks.load(it, ksPassword) }
                val key = ks.getKey("identity", ksPassword) as PrivateKey
                val cert = ks.getCertificate("identity") as X509Certificate
                return AndroidLocalIdentity(
                    deviceId = deviceId,
                    deviceName = defaultDeviceName,
                    privateKey = key,
                    certificate = cert,
                    certFingerprint = computeCertificateFingerprint(cert)
                )
            } catch (_: Exception) {
                // Regenerate cleanly if corrupted
            }
        }

        val deviceId = UUID.randomUUID().toString()
        val kpg = KeyPairGenerator.getInstance("EC")
        kpg.initialize(ECGenParameterSpec("secp256r1"), secureRandom)
        val keyPair = kpg.generateKeyPair()

        val now = System.currentTimeMillis()
        val notBefore = Date(now - 5 * 60 * 1000L)
        val notAfter = Date(now + 10L * 365 * 24 * 60 * 60 * 1000L)
        val subject = X500Name("CN=$deviceId, O=NEXLINK Device Mesh")
        val serial = BigInteger(128, secureRandom)

        val certBuilder = JcaX509v3CertificateBuilder(
            subject,
            serial,
            notBefore,
            notAfter,
            subject,
            keyPair.public
        )

        certBuilder.addExtension(Extension.basicConstraints, false, BasicConstraints(false))
        certBuilder.addExtension(
            Extension.keyUsage,
            true,
            KeyUsage(KeyUsage.digitalSignature or KeyUsage.keyAgreement)
        )
        certBuilder.addExtension(
            Extension.extendedKeyUsage,
            false,
            ExtendedKeyUsage(arrayOf(KeyPurposeId.id_kp_serverAuth, KeyPurposeId.id_kp_clientAuth))
        )
        val altNames = GeneralNames(
            arrayOf(
                GeneralName(GeneralName.dNSName, "nexlink.local"),
                GeneralName(GeneralName.uniformResourceIdentifier, "urn:nexlink:device:$deviceId")
            )
        )
        certBuilder.addExtension(Extension.subjectAlternativeName, false, altNames)

        val signer = JcaContentSignerBuilder("SHA256withECDSA").build(keyPair.private)
        val certHolder = certBuilder.build(signer)
        val certificate = JcaX509CertificateConverter().getCertificate(certHolder)

        val ks = KeyStore.getInstance("PKCS12")
        ks.load(null, ksPassword)
        ks.setKeyEntry("identity", keyPair.private, ksPassword, arrayOf(certificate))
        ksFile.outputStream().use { ks.store(it, ksPassword) }
        idFile.writeText(deviceId)

        return AndroidLocalIdentity(
            deviceId = deviceId,
            deviceName = defaultDeviceName,
            privateKey = keyPair.private,
            certificate = certificate,
            certFingerprint = computeCertificateFingerprint(certificate)
        )
    }

    fun buildMutualTlsContext(
        identity: AndroidLocalIdentity,
        peerValidator: (X509Certificate) -> Boolean
    ): SSLContext {
        val kmStore = KeyStore.getInstance("PKCS12")
        val tempPass = "nexlink-session".toCharArray()
        kmStore.load(null, tempPass)
        kmStore.setKeyEntry("identity", identity.privateKey, tempPass, arrayOf(identity.certificate))

        val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
        kmf.init(kmStore, tempPass)

        val trustManager = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                val leaf = chain?.firstOrNull() ?: throw SecurityException("Missing client certificate")
                if (!peerValidator(leaf)) throw SecurityException("Client certificate rejected by NEXLINK pinning policy")
            }

            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                val leaf = chain?.firstOrNull() ?: throw SecurityException("Missing server certificate")
                if (!peerValidator(leaf)) throw SecurityException("Server certificate rejected by NEXLINK pinning policy")
            }

            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }

        val sslContext = SSLContext.getInstance("TLS")
        sslContext.init(kmf.keyManagers, arrayOf(trustManager), secureRandom)
        return sslContext
    }

    private val HEX_CHARS = "0123456789ABCDEF".toCharArray()

    fun ByteArray.toUpperHex(): String {
        val out = CharArray(size * 2)
        for (i in indices) {
            val v = this[i].toInt() and 0xFF
            out[i * 2] = HEX_CHARS[v ushr 4]
            out[i * 2 + 1] = HEX_CHARS[v and 0x0F]
        }
        return String(out)
    }

    fun computeCertificateFingerprint(cert: X509Certificate): String {
        val sha256 = MessageDigest.getInstance("SHA-256").digest(cert.encoded)
        return sha256.toUpperHex()
    }

    fun generateSecureNonce(byteCount: Int = 24): String {
        val bytes = ByteArray(byteCount)
        secureRandom.nextBytes(bytes)
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    }

    /**
     * Exact byte-for-byte wire match with Windows CryptographicIdentityService.ComputeSixDigitSas!
     * Always uses Locale.US so Arabic/Persian/Hindi device locales NEVER emit non-ASCII digits (e.g. ٤٨٢٩١٠)
     * that would break HMAC-SHA256 key agreement with Windows!
     */
    fun computeSixDigitSas(
        certFpA: String,
        certFpB: String,
        clientNonce: String,
        serverNonce: String
    ): String {
        val upA = certFpA.uppercase(java.util.Locale.ROOT)
        val upB = certFpB.uppercase(java.util.Locale.ROOT)
        val (first, second) = if (upA <= upB) upA to upB else upB to upA
        val canonical = "NEXLINK-SAS-V1|$first|$second|$clientNonce|$serverNonce"
        val digest = MessageDigest.getInstance("SHA-256").digest(canonical.toByteArray(StandardCharsets.UTF_8))
        val littleEndianUint = ByteBuffer.wrap(digest, 0, 4).order(ByteOrder.LITTLE_ENDIAN).int.toLong() and 0xFFFFFFFFL
        val code = littleEndianUint % 1_000_000L
        return String.format(java.util.Locale.US, "%06d", code)
    }

    fun computeQrTokenProof(tokenOrPin: String, clientCertFp: String, serverCertFp: String): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(tokenOrPin.toByteArray(StandardCharsets.UTF_8), "HmacSHA256"))
        val msg = "${clientCertFp.uppercase(java.util.Locale.ROOT)}|${serverCertFp.uppercase(java.util.Locale.ROOT)}".toByteArray(StandardCharsets.UTF_8)
        return mac.doFinal(msg).toUpperHex()
    }

    fun computeSasConfirmationHmac(sixDigitSas: String, signerCertFp: String, peerCertFp: String): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(sixDigitSas.toByteArray(StandardCharsets.UTF_8), "HmacSHA256"))
        val msg = "CONFIRM|${signerCertFp.uppercase(java.util.Locale.ROOT)}|${peerCertFp.uppercase(java.util.Locale.ROOT)}".toByteArray(StandardCharsets.UTF_8)
        return mac.doFinal(msg).toUpperHex()
    }
}
