package com.nexlink.companion.network

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import com.nexlink.companion.compatibility.AndroidCompatibilityLayer
import com.nexlink.companion.data.NexLinkAndroidDatabase
import com.nexlink.companion.data.TrustedPcRecord
import com.nexlink.companion.protocol.LengthPrefixedFrameIo
import com.nexlink.companion.protocol.ProtocolConstants
import com.nexlink.companion.protocol.ProtocolEnvelope
import com.nexlink.companion.protocol.toJson
import com.nexlink.companion.security.AndroidCryptoIdentity
import com.nexlink.companion.security.AndroidLocalIdentity
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.security.MessageDigest
import java.security.cert.X509Certificate
import java.util.concurrent.ConcurrentHashMap
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

data class DiscoveredWindowsPc(
    val deviceId: String,
    val deviceName: String,
    val host: String,
    val controlPort: Int,
    val transferPort: Int,
    val certFingerprint: String,
    val lastSeenMs: Long,
    val sourceUdpPort: Int = ProtocolConstants.DISCOVERY_UDP_PORT
)

data class PendingSasApproval(
    val pcName: String,
    val sixDigitSas: String,
    val onDecision: (Boolean) -> Unit
)

private data class PendingReversePairing(
    val expectedPcCertFp: String?,
    val qrOrPinToken: String?,
    val expiresAtMs: Long,
    val completion: CompletableDeferred<Result<TrustedPcRecord>>
)

class AndroidTransportEngine(
    private val context: Context,
    private val identity: AndroidLocalIdentity,
    private val database: NexLinkAndroidDatabase,
    private val onEnvelopeReceived: suspend (String, ProtocolEnvelope) -> Unit,
    private val onConnectedChanged: (TrustedPcRecord?) -> Unit,
    private val onSasPrompt: (PendingSasApproval) -> Unit
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _discoveredPcs = MutableStateFlow<List<DiscoveredWindowsPc>>(emptyList())
    val discoveredPcs: StateFlow<List<DiscoveredWindowsPc>> = _discoveredPcs

    private val _connectedPc = MutableStateFlow<TrustedPcRecord?>(null)
    val connectedPc: StateFlow<TrustedPcRecord?> = _connectedPc

    private val discoveredMap = ConcurrentHashMap<String, DiscoveredWindowsPc>()
    private val lastUnicastReplyMs = ConcurrentHashMap<String, Long>()
    private val pendingUploads = ConcurrentHashMap<String, File>()
    private val pendingDownloads = ConcurrentHashMap<String, Pair<File, String>>() // tempFile to expectedSha256

    @Volatile
    private var pendingReversePairing: PendingReversePairing? = null

    @Volatile
    private var incomingPairInProgress: Boolean = false

    @Volatile
    private var activeControlSocket: SSLSocket? = null
    private var discoveryJob: Job? = null
    private var serverAcceptJob: Job? = null
    private var transferServerJob: Job? = null
    private var reconnectJob: Job? = null

    fun start() {
        if (discoveryJob == null) {
            discoveryJob = scope.launch { runUdpDiscoveryLoop() }
        }
        if (serverAcceptJob == null) {
            serverAcceptJob = scope.launch { runControlServerLoop() }
        }
        if (transferServerJob == null) {
            transferServerJob = scope.launch { runBinaryTransferServerLoop() }
        }
        if (reconnectJob == null) {
            reconnectJob = scope.launch { runAutoReconnectLoop() }
        }
    }

    fun stop() {
        discoveryJob?.cancel()
        serverAcceptJob?.cancel()
        transferServerJob?.cancel()
        reconnectJob?.cancel()
        disconnectCurrentPc()
    }

    fun disconnectCurrentPc() {
        try {
            activeControlSocket?.close()
        } catch (_: Exception) {
        }
        activeControlSocket = null
        _connectedPc.value = null
        onConnectedChanged(null)
    }

    private fun buildBeaconJson(
        reverseConnectRequested: Boolean = false,
        targetDeviceId: String? = null
    ): JSONObject = JSONObject().apply {
        put("schema", ProtocolConstants.DISCOVERY_SCHEMA)
        put("deviceId", identity.deviceId)
        put("deviceName", identity.deviceName)
        put("platform", "android")
        put("manufacturer", Build.MANUFACTURER)
        put("model", Build.MODEL)
        put("osVersion", Build.VERSION.RELEASE ?: "14")
        put("apiLevel", Build.VERSION.SDK_INT)
        put("controlPort", ProtocolConstants.CONTROL_TLS_PORT)
        put("transferPort", ProtocolConstants.TRANSFER_TLS_PORT)
        put("certFingerprint", identity.certFingerprint)
        put("timestamp", System.currentTimeMillis())
        if (reverseConnectRequested) {
            put("reverseConnectRequested", true)
        }
        if (!targetDeviceId.isNullOrBlank()) {
            put("targetDeviceId", targetDeviceId)
        }
    }

    suspend fun broadcastDiscoveryBeacon() = withContext(Dispatchers.IO) {
        try {
            val bytes = buildBeaconJson().toString().toByteArray(Charsets.UTF_8)
            DatagramSocket().use { sock ->
                sock.broadcast = true
                runCatching {
                    sock.send(DatagramPacket(bytes, bytes.size, InetAddress.getByName(ProtocolConstants.MULTICAST_ADDRESS), ProtocolConstants.DISCOVERY_UDP_PORT))
                }
                runCatching {
                    sock.send(DatagramPacket(bytes, bytes.size, InetAddress.getByName("255.255.255.255"), ProtocolConstants.DISCOVERY_UDP_PORT))
                }
                for (pc in discoveredMap.values) {
                    runCatching {
                        sock.send(DatagramPacket(bytes, bytes.size, InetAddress.getByName(pc.host), pc.sourceUdpPort))
                    }
                }
            }
        } catch (_: Exception) {
        }
    }

    private suspend fun sendReverseConnectUdpSignal(targetHost: String, targetDeviceId: String?) = withContext(Dispatchers.IO) {
        try {
            val matchedPc = discoveredMap.values.firstOrNull { it.host == targetHost }
            val udpPort = matchedPc?.sourceUdpPort ?: ProtocolConstants.DISCOVERY_UDP_PORT
            val bytes = buildBeaconJson(
                reverseConnectRequested = true,
                targetDeviceId = targetDeviceId ?: matchedPc?.deviceId
            ).toString().toByteArray(Charsets.UTF_8)

            DatagramSocket().use { sock ->
                sock.broadcast = true
                val targetAddr = InetAddress.getByName(targetHost)
                runCatching { sock.send(DatagramPacket(bytes, bytes.size, targetAddr, udpPort)) }
                runCatching { sock.send(DatagramPacket(bytes, bytes.size, targetAddr, ProtocolConstants.DISCOVERY_UDP_PORT)) }
                runCatching { sock.send(DatagramPacket(bytes, bytes.size, InetAddress.getByName("255.255.255.255"), ProtocolConstants.DISCOVERY_UDP_PORT)) }
            }
        } catch (_: Exception) {
        }
    }

    suspend fun sendEnvelope(envelope: ProtocolEnvelope): Boolean = withContext(Dispatchers.IO) {
        val sock = activeControlSocket ?: return@withContext false
        return@withContext try {
            LengthPrefixedFrameIo.writeEnvelope(sock.outputStream, envelope)
            true
        } catch (_: Exception) {
            disconnectCurrentPc()
            false
        }
    }

    suspend fun pairOrConnectOutbound(
        host: String,
        port: Int,
        expectedServerCertFp: String? = null,
        qrOrManualPinToken: String? = null
    ): Result<TrustedPcRecord> = withContext(Dispatchers.IO) {
        var observedPeerCert: X509Certificate? = null
        var observedPeerFp = ""

        val directResult: Result<TrustedPcRecord> = try {
            val sslContext = AndroidCryptoIdentity.buildMutualTlsContext(identity) { peerCert ->
                observedPeerCert = peerCert
                observedPeerFp = AndroidCryptoIdentity.computeCertificateFingerprint(peerCert)
                expectedServerCertFp == null || observedPeerFp.equals(expectedServerCertFp, ignoreCase = true)
            }

            val socket = sslContext.socketFactory.createSocket() as SSLSocket
            socket.tcpNoDelay = true
            socket.connect(InetSocketAddress(host, port), 2400)
            socket.soTimeout = 45_000
            socket.startHandshake()
            socket.soTimeout = 0

            if (observedPeerCert == null || observedPeerFp.isEmpty()) {
                socket.close()
                Result.failure(SecurityException("Windows PC did not present a valid certificate."))
            } else {
                completeOutboundHandshakeOnConnectedSocket(socket, host, port, observedPeerFp, qrOrManualPinToken)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }

        if (directResult.isSuccess) {
            return@withContext directResult
        }

        val err = directResult.exceptionOrNull()
        val isNetworkBlocked = err is java.io.IOException && err !is javax.net.ssl.SSLException
        if (!isNetworkBlocked || host == "127.0.0.1" || host == "localhost") {
            return@withContext directResult
        }

        // Direct Phone -> PC:45991 timed out (e.g. Windows Public Wi-Fi Firewall blocking inbound TCP).
        // Trigger automatic Reverse-Connect so Windows connects OUTBOUND (PC -> Phone:45991)!
        val reverseDeferred = CompletableDeferred<Result<TrustedPcRecord>>()
        val pending = PendingReversePairing(
            expectedPcCertFp = expectedServerCertFp,
            qrOrPinToken = qrOrManualPinToken,
            expiresAtMs = System.currentTimeMillis() + 60_000L,
            completion = reverseDeferred
        )
        pendingReversePairing = pending

        sendReverseConnectUdpSignal(host, targetDeviceId = null)

        val retrySignalJob = scope.launch {
            delay(2500L)
            if (!incomingPairInProgress && _connectedPc.value == null) {
                sendReverseConnectUdpSignal(host, targetDeviceId = null)
            }
        }

        val callbackOutcome = withTimeoutOrNull(90_000L) {
            reverseDeferred.await()
        }
        retrySignalJob.cancel()

        if (pendingReversePairing === pending) {
            pendingReversePairing = null
        }

        if (callbackOutcome != null) {
            return@withContext callbackOutcome
        }

        _connectedPc.value?.let { alreadyConnected ->
            if (expectedServerCertFp == null || alreadyConnected.certFingerprint.equals(expectedServerCertFp, ignoreCase = true)) {
                return@withContext Result.success(alreadyConnected)
            }
        }

        Result.failure(
            java.io.IOException(
                "Windows Firewall blocked inbound port $port on $host. Open PhoneBridge on your PC -> Devices & Rules -> click 'Pair / Connect' next to your phone."
            )
        )
    }

    private suspend fun completeOutboundHandshakeOnConnectedSocket(
        socket: SSLSocket,
        host: String,
        port: Int,
        observedPeerFp: String,
        qrOrManualPinToken: String?
    ): Result<TrustedPcRecord> {
        val existingTrusted = database.getTrustedPcs().firstOrNull {
            it.certFingerprint.equals(observedPeerFp, ignoreCase = true)
        }

        if (existingTrusted != null) {
            val helloPayload = buildAndroidHelloJson()
            LengthPrefixedFrameIo.writeEnvelope(
                socket.outputStream,
                ProtocolEnvelope(
                    type = "session.hello",
                    sourceDeviceId = identity.deviceId,
                    targetDeviceId = existingTrusted.deviceId,
                    payload = helloPayload
                )
            )
            val ack = LengthPrefixedFrameIo.readEnvelope(socket.inputStream)
            if (ack?.type != "session.hello.ack") {
                socket.close()
                return Result.failure(SecurityException("Session rejected by Windows PC (trust may have been revoked)."))
            }
            val transferPort = ack.payload?.optInt("transferPort", ProtocolConstants.TRANSFER_TLS_PORT)
                ?: ProtocolConstants.TRANSFER_TLS_PORT
            val updated = existingTrusted.copy(
                lastHost = host,
                controlPort = port,
                transferPort = transferPort,
                lastConnectedMs = System.currentTimeMillis()
            )
            database.upsertTrustedPc(updated)
            activateAuthenticatedSocket(socket, updated)
            return Result.success(updated)
        }

        val clientNonce = AndroidCryptoIdentity.generateSecureNonce(24)
        val qrProof = qrOrManualPinToken?.takeIf { it.isNotBlank() }?.let {
            AndroidCryptoIdentity.computeQrTokenProof(it.trim(), identity.certFingerprint, observedPeerFp)
        }

        val reqPayload = JSONObject().apply {
            put("deviceId", identity.deviceId)
            put("deviceName", identity.deviceName)
            put("platform", "android")
            put("manufacturer", Build.MANUFACTURER)
            put("model", Build.MODEL)
            put("osVersion", Build.VERSION.RELEASE ?: "14")
            put("apiLevel", Build.VERSION.SDK_INT)
            put("certFingerprint", identity.certFingerprint)
            put("clientNonce", clientNonce)
            if (qrProof != null) put("qrTokenProof", qrProof)
            put("capabilities", AndroidCompatibilityLayer.probeCapabilities(context).toJson())
            put("transferPort", ProtocolConstants.TRANSFER_TLS_PORT)
        }

        LengthPrefixedFrameIo.writeEnvelope(
            socket.outputStream,
            ProtocolEnvelope(type = "pair.request", sourceDeviceId = identity.deviceId, payload = reqPayload)
        )

        val challengeEnv = LengthPrefixedFrameIo.readEnvelope(socket.inputStream)
        val challenge = challengeEnv?.payload
        if (challengeEnv?.type != "pair.challenge" || challenge == null) {
            socket.close()
            return Result.failure(IllegalStateException("Unexpected pairing response from PC."))
        }

        val serverId = challenge.getString("serverDeviceId")
        val serverName = challenge.getString("serverDeviceName")
        val serverNonce = challenge.getString("serverNonce")
        val qrAccepted = challenge.optBoolean("qrTokenAccepted", false)
        val serverTransferPort = challenge.optInt("serverTransferPort", ProtocolConstants.TRANSFER_TLS_PORT)

        val sas = AndroidCryptoIdentity.computeSixDigitSas(
            identity.certFingerprint,
            observedPeerFp,
            clientNonce,
            serverNonce
        )

        val userApproved = if (qrAccepted) {
            true
        } else {
            val decisionDeferred = CompletableDeferred<Boolean>()
            onSasPrompt(PendingSasApproval(serverName, sas) { decisionDeferred.complete(it) })
            decisionDeferred.await()
        }

        val clientHmac = AndroidCryptoIdentity.computeSasConfirmationHmac(sas, identity.certFingerprint, observedPeerFp)
        val confirmPayload = JSONObject().apply {
            put("sasConfirmationHmac", clientHmac)
            put("approved", userApproved)
        }
        LengthPrefixedFrameIo.writeEnvelope(
            socket.outputStream,
            ProtocolEnvelope(
                type = "pair.confirm",
                sourceDeviceId = identity.deviceId,
                targetDeviceId = serverId,
                payload = confirmPayload
            )
        )

        if (!userApproved) {
            socket.close()
            return Result.failure(SecurityException("Pairing cancelled by user."))
        }

        val serverConfirm = LengthPrefixedFrameIo.readEnvelope(socket.inputStream)
        val expectedServerHmac = AndroidCryptoIdentity.computeSasConfirmationHmac(sas, observedPeerFp, identity.certFingerprint)
        val actualServerHmac = serverConfirm?.payload?.optString("sasConfirmationHmac") ?: ""

        if (serverConfirm?.type == "pair.reject") {
            val reason = serverConfirm.payload?.optString("message")
                ?.takeIf { it.isNotBlank() }
                ?: "Pairing was declined on your PC screen."
            socket.close()
            return Result.failure(SecurityException(reason))
        }

        if (serverConfirm?.type != "pair.confirm" ||
            !serverConfirm.payload!!.optBoolean("approved", false) ||
            !actualServerHmac.equals(expectedServerHmac, ignoreCase = true)
        ) {
            socket.close()
            return Result.failure(SecurityException("PC rejected pairing or SAS verification failed."))
        }

        val now = System.currentTimeMillis()
        val record = TrustedPcRecord(
            deviceId = serverId,
            deviceName = serverName,
            certFingerprint = observedPeerFp,
            lastHost = host,
            controlPort = port,
            transferPort = serverTransferPort,
            pairedAtMs = now,
            lastConnectedMs = now,
            autoReconnect = true
        )
        database.upsertTrustedPc(record)
        activateAuthenticatedSocket(socket, record)
        return Result.success(record)
    }

    private fun activateAuthenticatedSocket(socket: SSLSocket, pc: TrustedPcRecord) {
        try {
            activeControlSocket?.close()
        } catch (_: Exception) {
        }
        activeControlSocket = socket
        _connectedPc.value = pc
        onConnectedChanged(pc)

        scope.launch {
            try {
                while (isActive && !socket.isClosed) {
                    val env = LengthPrefixedFrameIo.readEnvelope(socket.inputStream) ?: break
                    when (env.type) {
                        "session.ping" -> {
                            val sentMs = env.payload?.optLong("sentUnixMs", System.currentTimeMillis()) ?: System.currentTimeMillis()
                            sendEnvelope(
                                ProtocolEnvelope(
                                    type = "session.pong",
                                    sourceDeviceId = identity.deviceId,
                                    targetDeviceId = pc.deviceId,
                                    correlationId = env.id,
                                    payload = JSONObject().put("sentUnixMs", sentMs)
                                )
                            )
                        }
                        "pair.unpair" -> {
                            database.removeTrustedPc(pc.deviceId)
                            break
                        }
                        "transfer.accept" -> {
                            val tid = env.payload?.optString("transferId") ?: ""
                            val resumeOffset = env.payload?.optLong("resumeOffsetBytes", 0L) ?: 0L
                            val file = pendingUploads[tid]
                            if (file != null) {
                                launch { streamFileToWindows(pc, tid, file, resumeOffset) }
                            }
                        }
                        "transfer.offer" -> {
                            val offer = env.payload
                            if (offer != null) {
                                handleIncomingWindowsFileOffer(pc, offer)
                            }
                        }
                        else -> launch { onEnvelopeReceived(pc.deviceId, env) }
                    }
                }
            } catch (_: Exception) {
            } finally {
                if (activeControlSocket === socket) {
                    disconnectCurrentPc()
                }
            }
        }
    }

    suspend fun offerAndUploadFileToWindows(file: File, mimeType: String = "application/octet-stream"): Boolean =
        withContext(Dispatchers.IO) {
            val pc = _connectedPc.value ?: return@withContext false
            if (!file.exists()) return@withContext false
            val sha256 = computeFileSha256(file)
            val transferId = java.util.UUID.randomUUID().toString().replace("-", "")
            pendingUploads[transferId] = file

            val offerPayload = JSONObject().apply {
                put("transferId", transferId)
                put("batchId", transferId)
                put("fileName", file.name)
                put("relativePath", file.absolutePath)
                put("sizeBytes", file.length())
                put("sha256", sha256)
                put("mimeType", mimeType)
                put("resumeOffsetBytes", 0L)
            }
            sendEnvelope(
                ProtocolEnvelope(
                    type = "transfer.offer",
                    sourceDeviceId = identity.deviceId,
                    targetDeviceId = pc.deviceId,
                    payload = offerPayload
                )
            )
        }

    private suspend fun streamFileToWindows(pc: TrustedPcRecord, transferId: String, file: File, resumeOffset: Long) =
        withContext(Dispatchers.IO) {
            try {
                val sslContext = AndroidCryptoIdentity.buildMutualTlsContext(identity) { cert ->
                    AndroidCryptoIdentity.computeCertificateFingerprint(cert).equals(pc.certFingerprint, ignoreCase = true)
                }
                val sock = sslContext.socketFactory.createSocket() as SSLSocket
                sock.tcpNoDelay = true
                sock.connect(InetSocketAddress(pc.lastHost, pc.transferPort), 1600)
                sock.use {
                    it.startHandshake()

                    val header = JSONObject().apply {
                        put("transferId", transferId)
                        put("offsetBytes", resumeOffset)
                        put("lengthBytes", file.length() - resumeOffset)
                        put("direction", "push")
                    }
                    LengthPrefixedFrameIo.writeJson(it.outputStream, header)
                    val ack = LengthPrefixedFrameIo.readJson(it.inputStream) ?: return@withContext
                    if (ack.optString("status") != "ready") return@withContext

                    pendingUploads.remove(transferId)
                    val actualOffset = ack.optLong("resumeOffsetBytes", 0L)
                    FileInputStream(file).use { fis ->
                        if (actualOffset > 0) fis.skip(actualOffset)
                        val buf = ByteArray(ProtocolConstants.STREAM_CHUNK_BYTES)
                        while (true) {
                            val read = fis.read(buf)
                            if (read <= 0) break
                            it.outputStream.write(buf, 0, read)
                        }
                        it.outputStream.flush()
                    }
                }
            } catch (_: Exception) {
                // Keep file in pendingUploads[transferId] so Windows outbound pull fallback can stream it directly!
            }
        }

    private suspend fun handleIncomingWindowsFileOffer(pc: TrustedPcRecord, offer: JSONObject) {
        val transferId = offer.getString("transferId")
        val rawName = File(offer.getString("fileName")).name.replace(Regex("[^a-zA-Z0-9._\\- ()]"), "_")
        val sha256 = offer.optString("sha256", "")
        val inboxDir = File(context.getExternalFilesDir(null), "Incoming").apply { mkdirs() }
        val partFile = File(inboxDir, "$rawName.nexpart")
        val resumeOffset = if (partFile.exists()) partFile.length() else 0L
        pendingDownloads[transferId] = partFile to sha256

        val acceptPayload = JSONObject().apply {
            put("transferId", transferId)
            put("accepted", true)
            put("resumeOffsetBytes", resumeOffset)
        }
        sendEnvelope(
            ProtocolEnvelope(
                type = "transfer.accept",
                sourceDeviceId = identity.deviceId,
                targetDeviceId = pc.deviceId,
                payload = acceptPayload
            )
        )
    }

    private suspend fun runUdpDiscoveryLoop() {
        val wifi = context.applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager
        val lock = wifi?.createMulticastLock("nexlink_discovery_lock")?.apply { setReferenceCounted(false) }
        try {
            lock?.acquire()
            DatagramSocket(null).use { sock ->
                sock.reuseAddress = true
                sock.broadcast = true
                sock.bind(InetSocketAddress(ProtocolConstants.DISCOVERY_UDP_PORT))
                val buf = ByteArray(4096)
                while (scope.isActive) {
                    val packet = DatagramPacket(buf, buf.size)
                    sock.receive(packet)
                    val text = String(packet.data, 0, packet.length, Charsets.UTF_8)
                    val json = runCatching { JSONObject(text) }.getOrNull() ?: continue
                    if (json.optString("schema") != ProtocolConstants.DISCOVERY_SCHEMA) continue
                    val devId = json.optString("deviceId")
                    if (devId.isBlank() || devId == identity.deviceId) continue

                    val senderIp = packet.address.hostAddress ?: continue
                    val senderPort = if (packet.port > 0) packet.port else ProtocolConstants.DISCOVERY_UDP_PORT

                    val pc = DiscoveredWindowsPc(
                        deviceId = devId,
                        deviceName = json.optString("deviceName", "Windows PC"),
                        host = senderIp,
                        controlPort = json.optInt("controlPort", ProtocolConstants.CONTROL_TLS_PORT),
                        transferPort = json.optInt("transferPort", ProtocolConstants.TRANSFER_TLS_PORT),
                        certFingerprint = json.optString("certFingerprint", ""),
                        lastSeenMs = System.currentTimeMillis(),
                        sourceUdpPort = senderPort
                    )
                    discoveredMap[devId] = pc
                    _discoveredPcs.value = discoveredMap.values.sortedByDescending { it.lastSeenMs }

                    // Unicast reply back through Windows Stateful Firewall's punched UDP port!
                    val now = System.currentTimeMillis()
                    val lastReply = lastUnicastReplyMs[devId] ?: 0L
                    if (now - lastReply >= 3000L) {
                        lastUnicastReplyMs[devId] = now
                        val replyBytes = buildBeaconJson().toString().toByteArray(Charsets.UTF_8)
                        runCatching {
                            sock.send(DatagramPacket(replyBytes, replyBytes.size, packet.address, senderPort))
                        }
                    }
                }
            }
        } catch (_: Exception) {
        } finally {
            if (lock?.isHeld == true) lock.release()
        }
    }

    private suspend fun runControlServerLoop() {
        try {
            val sslContext = AndroidCryptoIdentity.buildMutualTlsContext(identity) { true }
            val server = sslContext.serverSocketFactory.createServerSocket(ProtocolConstants.CONTROL_TLS_PORT) as SSLServerSocket
            server.needClientAuth = true
            while (scope.isActive) {
                val client = server.accept() as SSLSocket
                client.tcpNoDelay = true
                scope.launch {
                    try {
                        client.soTimeout = 45_000
                        client.startHandshake()
                        val peerCert = client.session.peerCertificates.firstOrNull() as? X509Certificate ?: return@launch
                        val peerFp = AndroidCryptoIdentity.computeCertificateFingerprint(peerCert)
                        val firstEnv = LengthPrefixedFrameIo.readEnvelope(client.inputStream) ?: return@launch

                        when (firstEnv.type) {
                            "device.probe" -> {
                                LengthPrefixedFrameIo.writeEnvelope(
                                    client.outputStream,
                                    ProtocolEnvelope(
                                        type = "device.probe.ack",
                                        sourceDeviceId = identity.deviceId,
                                        targetDeviceId = firstEnv.sourceDeviceId,
                                        correlationId = firstEnv.id,
                                        payload = buildBeaconJson()
                                    )
                                )
                                client.close()
                            }

                            "session.hello" -> {
                                val trusted = database.getTrustedPcs().firstOrNull {
                                    it.certFingerprint.equals(peerFp, ignoreCase = true)
                                }
                                if (trusted == null) {
                                    client.close()
                                    return@launch
                                }
                                client.soTimeout = 0
                                LengthPrefixedFrameIo.writeEnvelope(
                                    client.outputStream,
                                    ProtocolEnvelope(
                                        type = "session.hello.ack",
                                        sourceDeviceId = identity.deviceId,
                                        targetDeviceId = trusted.deviceId,
                                        correlationId = firstEnv.id,
                                        payload = buildAndroidHelloJson()
                                    )
                                )
                                val host = client.inetAddress.hostAddress ?: trusted.lastHost
                                val updated = trusted.copy(lastHost = host, lastConnectedMs = System.currentTimeMillis())
                                database.upsertTrustedPc(updated)
                                activateAuthenticatedSocket(client, updated)
                                pendingReversePairing?.completion?.complete(Result.success(updated))
                            }

                            "pair.request" -> {
                                handleIncomingPcPairRequest(client, firstEnv, peerFp)
                            }

                            else -> client.close()
                        }
                    } catch (_: Exception) {
                        runCatching { client.close() }
                    }
                }
            }
        } catch (_: Exception) {
        }
    }

    private suspend fun handleIncomingPcPairRequest(
        client: SSLSocket,
        requestEnv: ProtocolEnvelope,
        actualPeerCertFp: String
    ) {
        if (incomingPairInProgress) {
            client.close()
            return
        }
        incomingPairInProgress = true
        try {
            client.soTimeout = 95_000
            val req = requestEnv.payload
            if (req == null || !req.optString("certFingerprint", "").equals(actualPeerCertFp, ignoreCase = true)) {
                client.close()
                return
            }

            val pcId = req.getString("deviceId")
            val pcName = req.optString("deviceName", "Windows PC")
            val clientNonce = req.getString("clientNonce")
            val pcTransferPort = req.optInt("transferPort", ProtocolConstants.TRANSFER_TLS_PORT)

            val now = System.currentTimeMillis()
            val reverseCtx = pendingReversePairing?.takeIf {
                it.expiresAtMs > now &&
                (it.expectedPcCertFp == null || it.expectedPcCertFp.equals(actualPeerCertFp, ignoreCase = true))
            }

            val reverseQrProof: String? = reverseCtx?.qrOrPinToken?.takeIf { it.isNotBlank() }?.let { token ->
                AndroidCryptoIdentity.computeQrTokenProof(token.trim(), identity.certFingerprint, actualPeerCertFp)
            }

            val serverNonce = AndroidCryptoIdentity.generateSecureNonce(24)
            val sas = AndroidCryptoIdentity.computeSixDigitSas(
                actualPeerCertFp,
                identity.certFingerprint,
                clientNonce,
                serverNonce
            )

            val challengePayload = JSONObject().apply {
                put("serverDeviceId", identity.deviceId)
                put("serverDeviceName", identity.deviceName)
                put("serverCertFingerprint", identity.certFingerprint)
                put("serverNonce", serverNonce)
                put("qrTokenAccepted", false)
                put("serverTransferPort", ProtocolConstants.TRANSFER_TLS_PORT)
                put("sasAscii", true)
                if (reverseQrProof != null) {
                    put("reverseQrTokenProof", reverseQrProof)
                }
            }

            LengthPrefixedFrameIo.writeEnvelope(
                client.outputStream,
                ProtocolEnvelope(
                    type = "pair.challenge",
                    sourceDeviceId = identity.deviceId,
                    targetDeviceId = pcId,
                    correlationId = requestEnv.id,
                    payload = challengePayload
                )
            )

            // Wait for BOTH local SAS approval and PC's pair.confirm concurrently so order of clicking Approve never matters!
            val (localApproved, peerConfirmEnv) = coroutineScope {
                val peerReadJob = async(Dispatchers.IO) {
                    runCatching { LengthPrefixedFrameIo.readEnvelope(client.inputStream) }.getOrNull()
                }
                val approvedLocal = if (reverseQrProof != null) {
                    true
                } else {
                    val decisionDeferred = CompletableDeferred<Boolean>()
                    onSasPrompt(PendingSasApproval(pcName, sas) { decisionDeferred.complete(it) })
                    withTimeoutOrNull(90_000L) { decisionDeferred.await() } ?: false
                }
                if (!approvedLocal) {
                    runCatching { client.close() }
                }
                val peerEnv = if (approvedLocal) peerReadJob.await() else null
                approvedLocal to peerEnv
            }

            val peerConfirm = peerConfirmEnv?.payload
            val expectedPeerHmac = AndroidCryptoIdentity.computeSasConfirmationHmac(sas, actualPeerCertFp, identity.certFingerprint)
            val actualPeerHmac = peerConfirm?.optString("sasConfirmationHmac") ?: ""

            if (!localApproved ||
                peerConfirmEnv?.type != "pair.confirm" ||
                peerConfirm == null ||
                !peerConfirm.optBoolean("approved", false) ||
                !actualPeerHmac.equals(expectedPeerHmac, ignoreCase = true)
            ) {
                runCatching {
                    LengthPrefixedFrameIo.writeEnvelope(
                        client.outputStream,
                        ProtocolEnvelope(
                            type = "pair.reject",
                            sourceDeviceId = identity.deviceId,
                            targetDeviceId = pcId,
                            payload = JSONObject().put("command", "pair").put("success", false).put("message", "Pairing declined or timed out (make sure to click Approve on BOTH Phone and PC).")
                        )
                    )
                }
                runCatching { client.close() }
                reverseCtx?.completion?.complete(
                    Result.failure(SecurityException("Make sure to click 'Approve & Trust' on BOTH your Phone and your PC screen!"))
                )
                return
            }

            val serverHmac = AndroidCryptoIdentity.computeSasConfirmationHmac(sas, identity.certFingerprint, actualPeerCertFp)
            LengthPrefixedFrameIo.writeEnvelope(
                client.outputStream,
                ProtocolEnvelope(
                    type = "pair.confirm",
                    sourceDeviceId = identity.deviceId,
                    targetDeviceId = pcId,
                    payload = JSONObject().put("sasConfirmationHmac", serverHmac).put("approved", true)
                )
            )

            client.soTimeout = 0
            val host = client.inetAddress.hostAddress ?: "127.0.0.1"
            val doneMs = System.currentTimeMillis()
            val record = TrustedPcRecord(
                deviceId = pcId,
                deviceName = pcName,
                certFingerprint = actualPeerCertFp,
                lastHost = host,
                controlPort = ProtocolConstants.CONTROL_TLS_PORT,
                transferPort = pcTransferPort,
                pairedAtMs = doneMs,
                lastConnectedMs = doneMs,
                autoReconnect = true
            )
            database.upsertTrustedPc(record)
            activateAuthenticatedSocket(client, record)
            reverseCtx?.completion?.complete(Result.success(record))
        } finally {
            incomingPairInProgress = false
        }
    }

    private suspend fun runBinaryTransferServerLoop() {
        try {
            val sslContext = AndroidCryptoIdentity.buildMutualTlsContext(identity) { cert ->
                val fp = AndroidCryptoIdentity.computeCertificateFingerprint(cert)
                database.getTrustedPcs().any { it.certFingerprint.equals(fp, ignoreCase = true) }
            }
            val server = sslContext.serverSocketFactory.createServerSocket(ProtocolConstants.TRANSFER_TLS_PORT) as SSLServerSocket
            server.needClientAuth = true
            while (scope.isActive) {
                val client = server.accept() as SSLSocket
                client.tcpNoDelay = true
                scope.launch {
                    try {
                        client.startHandshake()
                        val header = LengthPrefixedFrameIo.readJson(client.inputStream) ?: return@launch
                        val tid = header.getString("transferId")
                        val direction = header.optString("direction", "push")

                        if (direction == "pull") {
                            // Windows is pulling an offered Android file outbound (bypassing Windows Public Firewall!)
                            val srcFile = pendingUploads.remove(tid)
                            if (srcFile == null || !srcFile.exists()) {
                                LengthPrefixedFrameIo.writeJson(
                                    client.outputStream,
                                    JSONObject().put("status", "error").put("resumeOffsetBytes", 0)
                                )
                                return@launch
                            }
                            val offset = header.optLong("offsetBytes", 0L).coerceAtLeast(0L)
                            LengthPrefixedFrameIo.writeJson(
                                client.outputStream,
                                JSONObject().put("status", "ready").put("resumeOffsetBytes", offset)
                            )
                            FileInputStream(srcFile).use { fis ->
                                if (offset > 0) fis.skip(offset)
                                val buf = ByteArray(ProtocolConstants.STREAM_CHUNK_BYTES)
                                while (true) {
                                    val read = fis.read(buf)
                                    if (read <= 0) break
                                    client.outputStream.write(buf, 0, read)
                                }
                                client.outputStream.flush()
                            }
                            return@launch
                        }

                        val (partFile, expectedSha) = pendingDownloads.remove(tid) ?: return@launch
                        val resumeOffset = if (partFile.exists()) partFile.length() else 0L
                        val lengthBytes = header.getLong("lengthBytes")

                        LengthPrefixedFrameIo.writeJson(
                            client.outputStream,
                            JSONObject().put("status", "ready").put("resumeOffsetBytes", resumeOffset)
                        )

                        FileOutputStream(partFile, resumeOffset > 0).use { fos ->
                            val buf = ByteArray(ProtocolConstants.STREAM_CHUNK_BYTES)
                            var remaining = lengthBytes
                            while (remaining > 0) {
                                val read = client.inputStream.read(buf, 0, minOf(buf.size.toLong(), remaining).toInt())
                                if (read <= 0) break
                                fos.write(buf, 0, read)
                                remaining -= read
                            }
                            fos.flush()
                        }

                        val actualSha = computeFileSha256(partFile)
                        if (expectedSha.isEmpty() || actualSha.equals(expectedSha, ignoreCase = true)) {
                            val finalFile = File(partFile.parentFile, partFile.name.removeSuffix(".nexpart"))
                            partFile.renameTo(finalFile)
                        } else {
                            partFile.delete()
                        }
                    } catch (_: Exception) {
                    } finally {
                        runCatching { client.close() }
                    }
                }
            }
        } catch (_: Exception) {
        }
    }

    private suspend fun runAutoReconnectLoop() {
        while (scope.isActive) {
            delay(8_000)
            if (_connectedPc.value != null) continue
            val candidate = database.getTrustedPcs().firstOrNull { it.autoReconnect } ?: continue
            pairOrConnectOutbound(candidate.lastHost, candidate.controlPort, candidate.certFingerprint)
        }
    }

    private fun buildAndroidHelloJson(): JSONObject = JSONObject().apply {
        put("deviceId", identity.deviceId)
        put("deviceName", identity.deviceName)
        put("platform", "android")
        put("manufacturer", Build.MANUFACTURER)
        put("model", Build.MODEL)
        put("osVersion", Build.VERSION.RELEASE ?: "14")
        put("apiLevel", Build.VERSION.SDK_INT)
        put("transferPort", ProtocolConstants.TRANSFER_TLS_PORT)
        put("capabilities", AndroidCompatibilityLayer.probeCapabilities(context).toJson())
    }

    private fun computeFileSha256(file: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        FileInputStream(file).use { fis ->
            val buf = ByteArray(65536)
            while (true) {
                val r = fis.read(buf)
                if (r <= 0) break
                md.update(buf, 0, r)
            }
        }
        return with(AndroidCryptoIdentity) { md.digest().toUpperHex() }
    }
}
