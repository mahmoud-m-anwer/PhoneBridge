package com.nexlink.companion

import android.Manifest
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.ChevronRight
import androidx.compose.material.icons.outlined.Close
import androidx.compose.material.icons.outlined.Computer
import androidx.compose.material.icons.outlined.ContentPaste
import androidx.compose.material.icons.outlined.DeleteOutline
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material.icons.outlined.Lock
import androidx.compose.material.icons.outlined.Palette
import androidx.compose.material.icons.outlined.QrCodeScanner
import androidx.compose.material.icons.outlined.RadioButtonUnchecked
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material.icons.outlined.Security
import androidx.compose.material.icons.outlined.Smartphone
import androidx.compose.material.icons.outlined.Tune
import androidx.compose.material.icons.outlined.UploadFile
import androidx.compose.material.icons.outlined.Wifi
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import com.google.zxing.BinaryBitmap
import com.google.zxing.MultiFormatReader
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.HybridBinarizer
import com.nexlink.companion.compatibility.AndroidCompatibilityLayer
import com.nexlink.companion.protocol.ParsedQrPayload
import com.nexlink.companion.service.ClipboardSyncTrampolineActivity
import com.nexlink.companion.service.NexLinkConnectionService
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.Executors

// ============================================================================
//  THEME ENGINE — nine real identities, one of them a live animated RGB engine
// ============================================================================

private data class NexTheme(
    val id: String,
    val name: String,
    val tagline: String,
    val isDark: Boolean,
    val background: Color,
    val surface: Color,
    val surfaceVariant: Color,
    val elevated: Color,
    val border: Color,
    val textPrimary: Color,
    val textSecondary: Color,
    val textMuted: Color,
    val accent: Color,
    val accentSecondary: Color,
    val isRgb: Boolean = false
)

private val NexThemes = listOf(
    NexTheme(
        id = "nexlink", name = "PHONEBRIDGE",
        tagline = "Signature obsidian workspace with cyan-to-indigo light and floating glass.",
        isDark = true,
        background = Color(0xFF070B12), surface = Color(0xFF0F1724), surfaceVariant = Color(0xFF141E2E),
        elevated = Color(0xFF1A2638), border = Color(0xFF1E2A3D),
        textPrimary = Color(0xFFF5F9FF), textSecondary = Color(0xFF9DB0C8), textMuted = Color(0xFF6B7F9A),
        accent = Color(0xFF22D3EE), accentSecondary = Color(0xFF6366F1)
    ),
    NexTheme(
        id = "gaming", name = "GAMING RGB",
        tagline = "Live animated RGB light engine, tactical graphite glass and neon telemetry.",
        isDark = true,
        background = Color(0xFF05060A), surface = Color(0xFF0C0F16), surfaceVariant = Color(0xFF11151F),
        elevated = Color(0xFF171C28), border = Color(0xFF202637),
        textPrimary = Color(0xFFFFFFFF), textSecondary = Color(0xFFB8C0D4), textMuted = Color(0xFF77829A),
        accent = Color(0xFFFF2E88), accentSecondary = Color(0xFF00F0FF), isRgb = true
    ),
    NexTheme(
        id = "business", name = "BUSINESS",
        tagline = "Executive slate glass with precise cobalt signals and quiet contrast.",
        isDark = true,
        background = Color(0xFF0C1119), surface = Color(0xFF131C29), surfaceVariant = Color(0xFF182333),
        elevated = Color(0xFF1E2A3D), border = Color(0xFF223148),
        textPrimary = Color(0xFFF2F7FF), textSecondary = Color(0xFFB9C7DB), textMuted = Color(0xFF7F91AB),
        accent = Color(0xFF3B82F6), accentSecondary = Color(0xFF06B6D4)
    ),
    NexTheme(
        id = "minimal", name = "MINIMAL",
        tagline = "Studio monochrome geometry. Generous air, hairline rules and zero noise.",
        isDark = true,
        background = Color(0xFF101010), surface = Color(0xFF181818), surfaceVariant = Color(0xFF1E1E1E),
        elevated = Color(0xFF242424), border = Color(0xFF262626),
        textPrimary = Color(0xFFFAFAFA), textSecondary = Color(0xFFA8A8A8), textMuted = Color(0xFF747474),
        accent = Color(0xFFF5F5F5), accentSecondary = Color(0xFFA3A3A3)
    ),
    NexTheme(
        id = "light", name = "LIGHT",
        tagline = "Porcelain daylight surfaces, deep ink typography and soft cobalt elevation.",
        isDark = false,
        background = Color(0xFFEEF2F8), surface = Color(0xFFFFFFFF), surfaceVariant = Color(0xFFF4F7FC),
        elevated = Color(0xFFFFFFFF), border = Color(0xFFDDE5F0),
        textPrimary = Color(0xFF0B1526), textSecondary = Color(0xFF42526B), textMuted = Color(0xFF73839B),
        accent = Color(0xFF0EA5E9), accentSecondary = Color(0xFF6366F1)
    ),
    NexTheme(
        id = "amoled", name = "AMOLED",
        tagline = "True zero-luminance black canvas with electric mint and razor hairlines.",
        isDark = true,
        background = Color(0xFF000000), surface = Color(0xFF050607), surfaceVariant = Color(0xFF0B0D0F),
        elevated = Color(0xFF111417), border = Color(0xFF171B1F),
        textPrimary = Color(0xFFFFFFFF), textSecondary = Color(0xFFA7B0B8), textMuted = Color(0xFF6E7982),
        accent = Color(0xFF39FF88), accentSecondary = Color(0xFF00E5FF)
    ),
    NexTheme(
        id = "aurora", name = "AURORA",
        tagline = "Polar violet and arctic teal drifting across deep midnight glass.",
        isDark = true,
        background = Color(0xFF080B14), surface = Color(0xFF101628), surfaceVariant = Color(0xFF151D33),
        elevated = Color(0xFF1B2440), border = Color(0xFF1F2A47),
        textPrimary = Color(0xFFF2F6FF), textSecondary = Color(0xFFB4C1E0), textMuted = Color(0xFF7C8CB5),
        accent = Color(0xFFA78BFA), accentSecondary = Color(0xFF22D3EE)
    ),
    NexTheme(
        id = "sunset", name = "SUNSET",
        tagline = "Ember dusk with warm amber light, rose highlights and cinematic contrast.",
        isDark = true,
        background = Color(0xFF120A0B), surface = Color(0xFF1E1214), surfaceVariant = Color(0xFF26171A),
        elevated = Color(0xFF301D21), border = Color(0xFF342025),
        textPrimary = Color(0xFFFFF7F4), textSecondary = Color(0xFFE0BDB5), textMuted = Color(0xFFA9847C),
        accent = Color(0xFFFB923C), accentSecondary = Color(0xFFF43F5E)
    ),
    NexTheme(
        id = "nord", name = "NORD",
        tagline = "Arctic blue-grey calm with frost accents and low-contrast Nordic surfaces.",
        isDark = true,
        background = Color(0xFF0B1117), surface = Color(0xFF131C26), surfaceVariant = Color(0xFF18232F),
        elevated = Color(0xFF1E2B39), border = Color(0xFF223040),
        textPrimary = Color(0xFFECEFF4), textSecondary = Color(0xFFC0CBD8), textMuted = Color(0xFF8294A6),
        accent = Color(0xFF88C0D0), accentSecondary = Color(0xFFA3BE8C)
    )
)

private val LocalNexPalette = staticCompositionLocalOf { NexThemes.first() }

private fun readableOn(color: Color): Color {
    val luminance = 0.299f * color.red + 0.587f * color.green + 0.114f * color.blue
    return if (luminance > 0.62f) Color(0xFF0A0F18) else Color.White
}

private fun nexColorScheme(p: NexTheme): ColorScheme {
    val base = if (p.isDark) darkColorScheme() else lightColorScheme()
    return base.copy(
        primary = p.accent,
        onPrimary = readableOn(p.accent),
        primaryContainer = p.accent.copy(alpha = 0.18f),
        onPrimaryContainer = p.textPrimary,
        secondary = p.accentSecondary,
        onSecondary = readableOn(p.accentSecondary),
        background = p.background,
        onBackground = p.textPrimary,
        surface = p.surface,
        onSurface = p.textPrimary,
        surfaceVariant = p.surfaceVariant,
        onSurfaceVariant = p.textSecondary,
        outline = p.border,
        outlineVariant = p.border,
        error = Color(0xFFEF4444),
        onError = Color.White
    )
}

@Composable
private fun rememberRgbBrush(active: Boolean = true): Brush {
    if (!active) {
        return remember { Brush.linearGradient(listOf(Color(0xFFFF2E88), Color(0xFF00F0FF))) }
    }
    val transition = rememberInfiniteTransition(label = "rgb")
    val hue by transition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 9000, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "hue"
    )
    return Brush.linearGradient(
        listOf(
            Color.hsv(hue, 0.86f, 1f),
            Color.hsv((hue + 55f) % 360f, 0.86f, 1f),
            Color.hsv((hue + 120f) % 360f, 0.86f, 1f),
            Color.hsv((hue + 185f) % 360f, 0.86f, 1f),
            Color.hsv((hue + 250f) % 360f, 0.86f, 1f),
            Color.hsv((hue + 315f) % 360f, 0.86f, 1f)
        )
    )
}

class MainActivity : ComponentActivity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        startNexLinkServiceSafely()
        handleIncomingShareIntent(intent)

        setContent {
            NexLinkCompanionApp()
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIncomingShareIntent(intent)
    }

    private fun startNexLinkServiceSafely() {
        val svcIntent = Intent(this, NexLinkConnectionService::class.java)
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                startForegroundService(svcIntent)
            } else {
                startService(svcIntent)
            }
        } catch (_: Exception) {
            startService(svcIntent)
        }
    }

    private fun handleIncomingShareIntent(intent: Intent?) {
        val sharedIntent = intent ?: return
        if (sharedIntent.action != Intent.ACTION_SEND) return
        val svc = NexLinkConnectionService.activeInstance ?: return
        if (sharedIntent.type == "text/plain") {
            val sharedText = sharedIntent.getStringExtra(Intent.EXTRA_TEXT)
            if (!sharedText.isNullOrBlank()) {
                svc.pushClipboardTextToWindows(sharedText)
                Toast.makeText(this, "Sent text to Windows PC", Toast.LENGTH_SHORT).show()
            }
        } else {
            @Suppress("DEPRECATION")
            val streamUri = sharedIntent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM) ?: return
            val tempFile = copyUriToTempFile(this, streamUri) ?: return
            lifecycleScope.launch(Dispatchers.IO) {
                svc.transport.offerAndUploadFileToWindows(tempFile, sharedIntent.type ?: "application/octet-stream")
            }
            Toast.makeText(this, "Sending shared file to Windows PC...", Toast.LENGTH_SHORT).show()
        }
    }
}

private fun copyUriToTempFile(context: Context, uri: Uri): File? {
    return try {
        val outFile = File(context.cacheDir, "shared_${System.currentTimeMillis()}.bin")
        context.contentResolver.openInputStream(uri)?.use { input ->
            FileOutputStream(outFile).use { out -> input.copyTo(out) }
        }
        outFile
    } catch (_: Exception) {
        null
    }
}

@Composable
fun NexLinkCompanionApp() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val prefs = remember { context.getSharedPreferences("nexlink_ui", Context.MODE_PRIVATE) }
    var activeThemeId by remember { mutableStateOf(prefs.getString("theme_id", "nexlink") ?: "nexlink") }
    val palette = NexThemes.firstOrNull { it.id == activeThemeId } ?: NexThemes.first()
    val colorScheme = remember(palette) { nexColorScheme(palette) }
    // The RGB engine only runs while an animated theme is actually selected.
    val rgbBrush = rememberRgbBrush(palette.isRgb)
    val accentBrush = if (palette.isRgb) rgbBrush else Brush.linearGradient(listOf(palette.accent, palette.accentSecondary))

    fun applyTheme(id: String) {
        activeThemeId = id
        prefs.edit().putString("theme_id", id).apply()
    }

    var activeTab by remember { mutableIntStateOf(0) }
    var serviceRef by remember { mutableStateOf(NexLinkConnectionService.activeInstance) }
    var showQrScanner by remember { mutableStateOf(false) }
    var statusBanner by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(Unit) {
        while (serviceRef == null) {
            delay(250)
            serviceRef = NexLinkConnectionService.activeInstance
        }
        serviceRef?.transport?.broadcastDiscoveryBeacon()
    }

    LaunchedEffect(statusBanner) {
        if (statusBanner != null) {
            delay(6500)
            statusBanner = null
        }
    }

    val connectedPc = serviceRef?.transport?.connectedPc?.collectAsState()?.value
    val discoveredPcs = serviceRef?.transport?.discoveredPcs?.collectAsState()?.value ?: emptyList()
    val sasPrompt = serviceRef?.sasPrompt?.collectAsState()?.value

    val filePicker = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri != null && serviceRef != null) {
            scope.launch(Dispatchers.IO) {
                val temp = copyUriToTempFile(context, uri)
                if (temp != null) {
                    val sent = serviceRef!!.transport.offerAndUploadFileToWindows(temp)
                    statusBanner = if (sent) "Transfer started: ${temp.name}" else "No connected Windows PC."
                }
            }
        }
    }

    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) {
        serviceRef?.pushFullSyncData()
        statusBanner = "Permissions granted! Syncing contacts, call log & SMS to PC..."
    }

    MaterialTheme(colorScheme = colorScheme) {
        CompositionLocalProvider(
            LocalNexPalette provides palette,
            androidx.compose.ui.platform.LocalLayoutDirection provides androidx.compose.ui.unit.LayoutDirection.Ltr
        ) {
            Surface(modifier = Modifier.fillMaxSize(), color = palette.background) {

                if (sasPrompt != null) {
                    AlertDialog(
                        onDismissRequest = {
                            // Ignore accidental outside taps so holding the phone never auto-declines pairing!
                        },
                        properties = androidx.compose.ui.window.DialogProperties(
                            dismissOnClickOutside = false,
                            dismissOnBackPress = false
                        ),
                        containerColor = palette.elevated,
                        titleContentColor = palette.textPrimary,
                        textContentColor = palette.textSecondary,
                        shape = RoundedCornerShape(22.dp),
                        title = { Text("Verify Pairing Code", fontWeight = FontWeight.Bold) },
                        text = {
                            Column {
                                Text("Confirm that your Windows PC (${sasPrompt.pcName}) displays this exact 6-digit security code:")
                                Spacer(Modifier.height(14.dp))
                                Box(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clip(RoundedCornerShape(14.dp))
                                        .background(palette.surfaceVariant)
                                        .border(1.dp, palette.accent.copy(alpha = 0.55f), RoundedCornerShape(14.dp))
                                        .padding(vertical = 16.dp),
                                    contentAlignment = Alignment.Center
                                ) {
                                    Text(
                                        text = sasPrompt.sixDigitSas,
                                        fontSize = 34.sp,
                                        fontWeight = FontWeight.Bold,
                                        fontFamily = FontFamily.Monospace,
                                        color = palette.accent
                                    )
                                }
                                Spacer(Modifier.height(10.dp))
                                Text(
                                    "Tap 'Approve & Trust' on BOTH your Phone and your PC screen.",
                                    fontSize = 11.5.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    color = palette.accent
                                )
                            }
                        },
                        confirmButton = {
                            Button(
                                onClick = {
                                    sasPrompt.onDecision(true)
                                    serviceRef?.clearSasPrompt()
                                },
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = palette.accent,
                                    contentColor = readableOn(palette.accent)
                                )
                            ) { Text("Approve & Trust", fontWeight = FontWeight.SemiBold) }
                        },
                        dismissButton = {
                            TextButton(onClick = {
                                sasPrompt.onDecision(false)
                                serviceRef?.clearSasPrompt()
                            }) { Text("Reject", color = Color(0xFFEF4444)) }
                        }
                    )
                }

                Scaffold(
                    containerColor = palette.background,
                    bottomBar = {
                        NexBottomBar(activeTab = activeTab, onSelect = { activeTab = it })
                    }
                ) { innerPadding ->
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .padding(innerPadding)
                    ) {
                        AmbientBackdrop(palette)

                        Column(
                            modifier = Modifier
                                .fillMaxSize()
                                .padding(horizontal = 18.dp, vertical = 10.dp)
                        ) {
                            NexHeader(
                                connected = connectedPc != null,
                                accentBrush = accentBrush,
                                onCycleTheme = {
                                    val index = NexThemes.indexOfFirst { it.id == activeThemeId }
                                    applyTheme(NexThemes[(index + 1 + NexThemes.size) % NexThemes.size].id)
                                }
                            )

                            Spacer(Modifier.height(10.dp))
                            Box(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .height(3.dp)
                                    .clip(RoundedCornerShape(2.dp))
                                    .background(accentBrush)
                            )
                            Spacer(Modifier.height(12.dp))

                            if (statusBanner != null) {
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clip(RoundedCornerShape(13.dp))
                                        .background(palette.surface)
                                        .border(1.dp, palette.accent.copy(alpha = 0.45f), RoundedCornerShape(13.dp))
                                        .padding(start = 12.dp, end = 4.dp, top = 8.dp, bottom = 8.dp),
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Icon(Icons.Outlined.Info, contentDescription = null, tint = palette.accent, modifier = Modifier.size(17.dp))
                                    Spacer(Modifier.width(8.dp))
                                    Text(
                                        text = statusBanner!!,
                                        fontSize = 12.sp,
                                        color = palette.textPrimary,
                                        modifier = Modifier.weight(1f),
                                        maxLines = 3,
                                        overflow = TextOverflow.Ellipsis
                                    )
                                    IconButton(onClick = { statusBanner = null }, modifier = Modifier.size(28.dp)) {
                                        Icon(Icons.Outlined.Close, contentDescription = "Dismiss", tint = palette.textMuted, modifier = Modifier.size(14.dp))
                                    }
                                }
                                Spacer(Modifier.height(10.dp))
                            }

                            Box(modifier = Modifier.weight(1f)) {
                                when (activeTab) {
                                    0 -> BridgeTabContent(
                                        connectedPcName = connectedPc?.deviceName,
                                        connectedHost = connectedPc?.lastHost,
                                        discoveredPcs = discoveredPcs,
                                        showQrScanner = showQrScanner,
                                        accentBrush = accentBrush,
                                        onToggleQrScanner = { showQrScanner = !showQrScanner },
                                        onQrScanned = { rawQr ->
                                            showQrScanner = false
                                            val parsed = ParsedQrPayload.parse(rawQr)
                                            if (parsed == null || parsed.endpoints.isEmpty()) {
                                                statusBanner = "Invalid PhoneBridge QR code."
                                            } else {
                                                val ep = parsed.endpoints.first()
                                                val host = ep.substringBeforeLast(':')
                                                val port = ep.substringAfterLast(':').toIntOrNull() ?: 45991
                                                statusBanner = "Pairing with ${parsed.deviceName}..."
                                                scope.launch {
                                                    val res = serviceRef?.transport?.pairOrConnectOutbound(
                                                        host, port, parsed.certFp, parsed.token
                                                    )
                                                    statusBanner = res?.fold(
                                                        onSuccess = { "Paired & connected to ${it.deviceName}" },
                                                        onFailure = { "Pairing failed: ${it.message}" }
                                                    )
                                                }
                                            }
                                        },
                                        onManualConnect = { hostPort, pin ->
                                            val host = hostPort.substringBeforeLast(':').trim()
                                            val port = hostPort.substringAfterLast(':', "45991").toIntOrNull() ?: 45991
                                            statusBanner = "Connecting to $host:$port..."
                                            scope.launch {
                                                val res = serviceRef?.transport?.pairOrConnectOutbound(
                                                    host = host,
                                                    port = port,
                                                    qrOrManualPinToken = pin.ifBlank { null }
                                                )
                                                statusBanner = res?.fold(
                                                    onSuccess = { "Connected to ${it.deviceName}" },
                                                    onFailure = { "Connection error: ${it.message}" }
                                                )
                                            }
                                        },
                                        onRescanLan = {
                                            scope.launch { serviceRef?.transport?.broadcastDiscoveryBeacon() }
                                        },
                                        onSendClipboard = {
                                            context.startActivity(Intent(context, ClipboardSyncTrampolineActivity::class.java))
                                        },
                                        onSendFile = { filePicker.launch("*/*") },
                                        onDisconnect = { serviceRef?.transport?.disconnectCurrentPc() }
                                    )

                                    1 -> PermissionsAndOemTab(
                                        onRequestCorePermissions = {
                                            val perms = buildList {
                                                add(Manifest.permission.CAMERA)
                                                add(Manifest.permission.READ_CONTACTS)
                                                add(Manifest.permission.READ_PHONE_STATE)
                                                add(Manifest.permission.READ_CALL_LOG)
                                                add(Manifest.permission.CALL_PHONE)
                                                add(Manifest.permission.READ_SMS)
                                                add(Manifest.permission.SEND_SMS)
                                                add(Manifest.permission.RECEIVE_SMS)
                                                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                                                    add(Manifest.permission.ANSWER_PHONE_CALLS)
                                                }
                                                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                                                    add(Manifest.permission.BLUETOOTH_CONNECT)
                                                    add(Manifest.permission.BLUETOOTH_SCAN)
                                                }
                                                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                                                    add(Manifest.permission.POST_NOTIFICATIONS)
                                                    add(Manifest.permission.READ_MEDIA_IMAGES)
                                                    add(Manifest.permission.READ_MEDIA_VIDEO)
                                                } else {
                                                    add(Manifest.permission.READ_EXTERNAL_STORAGE)
                                                }
                                            }.toTypedArray()
                                            permissionLauncher.launch(perms)
                                        }
                                    )

                                    2 -> SecurityAndTrustedTab(serviceRef)

                                    3 -> ThemesTab(
                                        activeThemeId = activeThemeId,
                                        accentBrush = accentBrush,
                                        rgbBrush = rgbBrush,
                                        onSelectTheme = { applyTheme(it) }
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

// ============================================================================
//  CHROME — ambient light, header, bottom navigation
// ============================================================================

@Composable
private fun AmbientBackdrop(p: NexTheme) {
    Box(modifier = Modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .size(330.dp)
                .offset(x = (-150).dp, y = (-180).dp)
                .background(
                    Brush.radialGradient(
                        listOf(p.accent.copy(alpha = if (p.isDark) 0.20f else 0.12f), Color.Transparent)
                    ),
                    CircleShape
                )
        )
        Box(
            modifier = Modifier
                .size(300.dp)
                .align(Alignment.BottomEnd)
                .offset(x = 120.dp, y = 100.dp)
                .background(
                    Brush.radialGradient(
                        listOf(p.accentSecondary.copy(alpha = if (p.isDark) 0.14f else 0.09f), Color.Transparent)
                    ),
                    CircleShape
                )
        )
    }
}

@Composable
private fun NexHeader(connected: Boolean, accentBrush: Brush, onCycleTheme: () -> Unit) {
    val p = LocalNexPalette.current
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(
            modifier = Modifier
                .size(40.dp)
                .clip(RoundedCornerShape(12.dp))
                .background(Color(0xFF0D1326))
                .border(1.dp, p.border, RoundedCornerShape(12.dp)),
            contentAlignment = Alignment.Center
        ) {
            Image(
                painter = painterResource(R.drawable.ic_launcher_foreground),
                contentDescription = "PhoneBridge",
                modifier = Modifier.size(36.dp)
            )
        }

        Spacer(Modifier.width(9.dp))

        Column(modifier = Modifier.weight(1f)) {
            Text(
                "PhoneBridge",
                fontSize = 17.5.sp,
                fontWeight = FontWeight.Bold,
                letterSpacing = 0.3.sp,
                color = p.textPrimary,
                maxLines = 1,
                softWrap = false,
                overflow = TextOverflow.Ellipsis
            )
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    "CROSS-DEVICE OS",
                    fontSize = 7.5.sp,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = 0.8.sp,
                    color = p.textMuted,
                    maxLines = 1,
                    softWrap = false
                )
                Spacer(Modifier.width(5.dp))
                Box(Modifier.size(3.dp).clip(CircleShape).background(p.accent))
                Spacer(Modifier.width(5.dp))
                Text(
                    p.name,
                    fontSize = 7.5.sp,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = 0.5.sp,
                    color = p.accent,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }

        Spacer(Modifier.width(6.dp))
        StatusPill(connected)
        Spacer(Modifier.width(2.dp))
        IconButton(onClick = onCycleTheme, modifier = Modifier.size(36.dp)) {
            Icon(
                Icons.Outlined.Palette,
                contentDescription = "Cycle theme",
                tint = p.accent,
                modifier = Modifier.size(20.dp)
            )
        }
    }
}

@Composable
private fun StatusPill(connected: Boolean) {
    val color = if (connected) Color(0xFF22C55E) else Color(0xFFEF4444)
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(20.dp))
            .background(color.copy(alpha = 0.16f))
            .border(1.dp, color.copy(alpha = 0.6f), RoundedCornerShape(20.dp))
            .padding(horizontal = 9.dp, vertical = 5.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(Modifier.size(6.5.dp).clip(CircleShape).background(color))
        Spacer(Modifier.width(5.dp))
        Text(
            if (connected) "CONNECTED" else "NOT CONNECTED",
            fontSize = 8.5.sp,
            fontWeight = FontWeight.Bold,
            color = color,
            maxLines = 1,
            softWrap = false
        )
    }
}

@Composable
private fun NexBottomBar(activeTab: Int, onSelect: (Int) -> Unit) {
    val p = LocalNexPalette.current
    val items = listOf(
        Triple("Bridge", Icons.Outlined.Computer, 0),
        Triple("Access", Icons.Outlined.Tune, 1),
        Triple("Security", Icons.Outlined.Security, 2),
        Triple("Themes", Icons.Outlined.Palette, 3)
    )

    Surface(color = p.elevated, shadowElevation = 18.dp) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 10.dp, vertical = 7.dp),
            horizontalArrangement = Arrangement.spacedBy(5.dp)
        ) {
            items.forEach { (label, icon, index) ->
                val selected = activeTab == index
                Column(
                    modifier = Modifier
                        .weight(1f)
                        .clip(RoundedCornerShape(14.dp))
                        .background(if (selected) p.accent.copy(alpha = 0.14f) else Color.Transparent)
                        .border(
                            1.dp,
                            if (selected) p.accent.copy(alpha = 0.35f) else Color.Transparent,
                            RoundedCornerShape(14.dp)
                        )
                        .clickable { onSelect(index) }
                        .padding(vertical = 8.dp),
                    horizontalAlignment = Alignment.CenterHorizontally
                ) {
                    Icon(
                        icon,
                        contentDescription = label,
                        tint = if (selected) p.accent else p.textMuted,
                        modifier = Modifier.size(21.dp)
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        label,
                        fontSize = 10.sp,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium,
                        color = if (selected) p.accent else p.textMuted
                    )
                }
            }
        }
    }
}

// ============================================================================
//  REUSABLE SURFACES
// ============================================================================

@Composable
private fun NexCard(
    modifier: Modifier = Modifier,
    padding: Dp = 16.dp,
    borderColor: Color? = null,
    content: @Composable ColumnScope.() -> Unit
) {
    val p = LocalNexPalette.current
    Column(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(18.dp))
            .background(p.surface)
            .border(1.dp, borderColor ?: p.border, RoundedCornerShape(18.dp))
            .padding(padding),
        content = content
    )
}

@Composable
private fun IconTile(icon: ImageVector, tint: Color, size: Dp = 38.dp) {
    Box(
        modifier = Modifier
            .size(size)
            .clip(RoundedCornerShape(11.dp))
            .background(tint.copy(alpha = 0.13f))
            .border(1.dp, tint.copy(alpha = 0.35f), RoundedCornerShape(11.dp)),
        contentAlignment = Alignment.Center
    ) {
        Icon(icon, contentDescription = null, tint = tint, modifier = Modifier.size(size * 0.45f))
    }
}

// ============================================================================
//  BRIDGE TAB
// ============================================================================

@Composable
private fun BridgeTabContent(
    connectedPcName: String?,
    connectedHost: String?,
    discoveredPcs: List<com.nexlink.companion.network.DiscoveredWindowsPc>,
    showQrScanner: Boolean,
    accentBrush: Brush,
    onToggleQrScanner: () -> Unit,
    onQrScanned: (String) -> Unit,
    onManualConnect: (String, String) -> Unit,
    onRescanLan: () -> Unit,
    onSendClipboard: () -> Unit,
    onSendFile: () -> Unit,
    onDisconnect: () -> Unit
) {
    val context = LocalContext.current
    val p = LocalNexPalette.current
    var manualEndpoint by remember { mutableStateOf("") }
    var manualPin by remember { mutableStateOf("") }

    val cameraPermLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { granted ->
        if (granted) onToggleQrScanner()
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        if (connectedPcName != null) {
            item {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(18.dp))
                        .background(p.surface)
                        .border(1.2.dp, accentBrush, RoundedCornerShape(18.dp))
                ) {
                    Box(
                        modifier = Modifier
                            .matchParentSize()
                            .background(
                                Brush.linearGradient(
                                    listOf(p.accent.copy(alpha = 0.12f), Color.Transparent)
                                )
                            )
                    )
                    Column(modifier = Modifier.padding(16.dp)) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Box(
                                modifier = Modifier
                                    .size(42.dp)
                                    .clip(CircleShape)
                                    .background(Color(0xFF22C55E).copy(alpha = 0.14f))
                                    .border(1.dp, Color(0xFF22C55E).copy(alpha = 0.45f), CircleShape),
                                contentAlignment = Alignment.Center
                            ) {
                                Icon(Icons.Outlined.Lock, contentDescription = null, tint = Color(0xFF22C55E), modifier = Modifier.size(19.dp))
                            }
                            Spacer(Modifier.width(11.dp))
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    "CONNECTED TO $connectedPcName",
                                    fontSize = 15.5.sp,
                                    fontWeight = FontWeight.Bold,
                                    color = Color(0xFF22C55E),
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                                Text(
                                    "Mutual TLS 1.3 • $connectedHost",
                                    fontSize = 11.sp,
                                    color = p.textSecondary,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                            }
                            Row(
                                modifier = Modifier
                                    .clip(RoundedCornerShape(20.dp))
                                    .background(Color(0xFF22C55E).copy(alpha = 0.13f))
                                    .border(1.dp, Color(0xFF22C55E).copy(alpha = 0.4f), RoundedCornerShape(20.dp))
                                    .padding(horizontal = 8.dp, vertical = 4.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Box(Modifier.size(5.dp).clip(CircleShape).background(Color(0xFF22C55E)))
                                Spacer(Modifier.width(5.dp))
                                Text("SECURE", fontSize = 8.sp, fontWeight = FontWeight.Bold, color = Color(0xFF22C55E))
                            }
                        }

                        Spacer(Modifier.height(14.dp))

                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Button(
                                onClick = onSendClipboard,
                                modifier = Modifier.weight(1f).height(44.dp),
                                shape = RoundedCornerShape(12.dp),
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = p.accent,
                                    contentColor = readableOn(p.accent)
                                )
                            ) {
                                Icon(Icons.Outlined.ContentPaste, contentDescription = null, modifier = Modifier.size(17.dp))
                                Spacer(Modifier.width(6.dp))
                                Text("Clipboard", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                            }
                            OutlinedButton(
                                onClick = onSendFile,
                                modifier = Modifier.weight(1f).height(44.dp),
                                shape = RoundedCornerShape(12.dp),
                                border = BorderStroke(1.dp, p.border),
                                colors = ButtonDefaults.outlinedButtonColors(contentColor = p.textPrimary)
                            ) {
                                Icon(Icons.Outlined.UploadFile, contentDescription = null, modifier = Modifier.size(17.dp))
                                Spacer(Modifier.width(6.dp))
                                Text("Send File", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                            }
                        }

                        Spacer(Modifier.height(8.dp))

                        OutlinedButton(
                            onClick = onDisconnect,
                            modifier = Modifier.fillMaxWidth().height(42.dp),
                            shape = RoundedCornerShape(12.dp),
                            border = BorderStroke(1.dp, Color(0xFFEF4444).copy(alpha = 0.45f)),
                            colors = ButtonDefaults.outlinedButtonColors(contentColor = Color(0xFFEF4444))
                        ) {
                            Text("Disconnect Session", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                        }
                    }
                }
            }
        } else {
            item {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(14.dp))
                        .background(Color(0xFFEF4444).copy(alpha = 0.12f))
                        .border(1.dp, Color(0xFFEF4444).copy(alpha = 0.45f), RoundedCornerShape(14.dp))
                        .padding(horizontal = 14.dp, vertical = 11.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Box(Modifier.size(9.dp).clip(CircleShape).background(Color(0xFFEF4444)))
                    Spacer(Modifier.width(10.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("NOT CONNECTED TO PC", fontSize = 13.sp, fontWeight = FontWeight.Bold, color = Color(0xFFEF4444))
                        Text("Scan the PC QR code below or tap your PC under Nearby PCs.", fontSize = 11.sp, color = p.textSecondary)
                    }
                }
            }
        }

        item {
            NexCard {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconTile(Icons.Outlined.QrCodeScanner, p.accent)
                    Spacer(Modifier.width(11.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Pair with Windows PC", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = p.textPrimary)
                        Text("Encrypted pairing in a few seconds", fontSize = 11.sp, color = p.textMuted)
                    }
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(20.dp))
                            .background(p.accent.copy(alpha = 0.12f))
                            .padding(horizontal = 9.dp, vertical = 4.dp)
                    ) {
                        Text("MUTUAL TLS", fontSize = 7.5.sp, fontWeight = FontWeight.Bold, color = p.accent)
                    }
                }

                Spacer(Modifier.height(13.dp))

                Button(
                    onClick = {
                        if (AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.CAMERA)) {
                            onToggleQrScanner()
                        } else {
                            cameraPermLauncher.launch(Manifest.permission.CAMERA)
                        }
                    },
                    modifier = Modifier.fillMaxWidth().height(48.dp),
                    shape = RoundedCornerShape(13.dp),
                    colors = ButtonDefaults.buttonColors(
                        containerColor = p.accent,
                        contentColor = readableOn(p.accent)
                    )
                ) {
                    Icon(Icons.Outlined.QrCodeScanner, contentDescription = null, modifier = Modifier.size(19.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(
                        if (showQrScanner) "Close QR Scanner" else "Scan PhoneBridge QR Code",
                        fontWeight = FontWeight.Bold,
                        fontSize = 13.sp
                    )
                }

                if (showQrScanner) {
                    Spacer(Modifier.height(12.dp))
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(240.dp)
                            .clip(RoundedCornerShape(13.dp))
                            .border(1.dp, p.accent, RoundedCornerShape(13.dp))
                    ) {
                        CameraQrScannerView(onQrCodeDetected = onQrScanned)
                    }
                }

                Spacer(Modifier.height(15.dp))
                Text(
                    "MANUAL CONNECTION",
                    fontSize = 9.sp,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = 1.1.sp,
                    color = p.textMuted
                )
                Spacer(Modifier.height(7.dp))

                OutlinedTextField(
                    value = manualEndpoint,
                    onValueChange = { manualEndpoint = it },
                    label = { Text("PC IP:Port (127.0.0.1:45991 for USB)") },
                    singleLine = true,
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                )
                Spacer(Modifier.height(8.dp))
                Row(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    OutlinedTextField(
                        value = manualPin,
                        onValueChange = { manualPin = it },
                        label = { Text("6-digit PIN (optional)") },
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.weight(1f)
                    )
                    Button(
                        onClick = { if (manualEndpoint.isNotBlank()) onManualConnect(manualEndpoint, manualPin) },
                        enabled = manualEndpoint.isNotBlank(),
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.height(54.dp),
                        colors = ButtonDefaults.buttonColors(
                            containerColor = p.accent,
                            contentColor = readableOn(p.accent)
                        )
                    ) {
                        Text("Connect", fontWeight = FontWeight.SemiBold, fontSize = 12.sp)
                    }
                }
            }
        }

        item {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column {
                    Text("Nearby PCs", fontWeight = FontWeight.SemiBold, fontSize = 15.sp, color = p.textPrimary)
                    Text(
                        "${discoveredPcs.size} found on local Wi-Fi",
                        fontSize = 10.sp,
                        color = p.textMuted
                    )
                }
                TextButton(onClick = onRescanLan) {
                    Icon(Icons.Outlined.Refresh, contentDescription = null, modifier = Modifier.size(16.dp), tint = p.accent)
                    Spacer(Modifier.width(4.dp))
                    Text("Scan", color = p.accent, fontSize = 12.sp)
                }
            }
        }

        if (discoveredPcs.isEmpty()) {
            item {
                NexCard(padding = 14.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        IconTile(Icons.Outlined.Wifi, p.textMuted, size = 34.dp)
                        Spacer(Modifier.width(10.dp))
                        Text(
                            "Open PhoneBridge on your Windows PC on the same Wi-Fi network, or scan its QR code above.",
                            fontSize = 12.sp,
                            color = p.textSecondary
                        )
                    }
                }
            }
        } else {
            items(discoveredPcs) { pc ->
                NexCard(
                    modifier = Modifier.clickable { onManualConnect("${pc.host}:${pc.controlPort}", manualPin) },
                    padding = 13.dp
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        IconTile(Icons.Outlined.Computer, p.accent, size = 38.dp)
                        Spacer(Modifier.width(10.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(pc.deviceName, fontWeight = FontWeight.SemiBold, fontSize = 13.5.sp, color = p.textPrimary)
                            Text("${pc.host}:${pc.controlPort}", fontSize = 11.sp, color = p.textMuted)
                        }
                        Text("Pair", color = p.accent, fontWeight = FontWeight.SemiBold, fontSize = 12.sp)
                        Icon(Icons.Outlined.ChevronRight, contentDescription = null, tint = p.accent, modifier = Modifier.size(16.dp))
                    }
                }
            }
        }

        item { Spacer(Modifier.height(4.dp)) }
    }
}

// ============================================================================
//  PERMISSIONS TAB
// ============================================================================

@Composable
private fun PermissionsAndOemTab(onRequestCorePermissions: () -> Unit) {
    val context = LocalContext.current
    val p = LocalNexPalette.current
    val oem = remember { AndroidCompatibilityLayer.detectOemGuidance() }
    val nlsEnabled = AndroidCompatibilityLayer.isNotificationListenerEnabled(context)
    val batteryUnrestricted = AndroidCompatibilityLayer.isIgnoringBatteryOptimizations(context)
    val dndGranted = AndroidCompatibilityLayer.isDndPolicyGranted(context)
    val runtimeGranted = AndroidCompatibilityLayer.hasPermission(context, Manifest.permission.READ_CONTACTS)
    val grantedCount = listOf(nlsEnabled, batteryUnrestricted, runtimeGranted, dndGranted).count { it }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item {
            NexCard(borderColor = p.accent.copy(alpha = 0.35f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconTile(Icons.Outlined.Security, p.accent)
                    Spacer(Modifier.width(11.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Device readiness", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = p.textPrimary)
                        Text("$grantedCount of 4 protections active", fontSize = 11.sp, color = p.textMuted)
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                        repeat(4) { index ->
                            Box(
                                modifier = Modifier
                                    .size(8.dp)
                                    .clip(CircleShape)
                                    .background(if (index < grantedCount) Color(0xFF22C55E) else p.border)
                            )
                        }
                    }
                }
            }
        }

        item {
            PermissionRowCard(
                icon = Icons.Outlined.Info,
                title = "Real-Time Notification Bridge",
                subtitle = if (nlsEnabled) "Granted" else "Required for notifications, quick reply & media controls",
                granted = nlsEnabled,
                onClick = { context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) }
            )
        }

        item {
            PermissionRowCard(
                icon = Icons.Outlined.Lock,
                title = "Unrestricted Background Link",
                subtitle = if (batteryUnrestricted) "Exempted from battery optimization" else "Prevents the OS from dropping the TLS connection",
                granted = batteryUnrestricted,
                onClick = {
                    val intent = Intent(
                        Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
                        Uri.parse("package:${context.packageName}")
                    )
                    context.startActivity(intent)
                }
            )
        }

        item {
            PermissionRowCard(
                icon = Icons.Outlined.Tune,
                title = "Calls, SMS, Contacts, Bluetooth & Gallery",
                subtitle = "Grant runtime permissions for cellular calls, SMS sync, contacts and photos",
                granted = runtimeGranted,
                onClick = onRequestCorePermissions
            )
        }

        item {
            PermissionRowCard(
                icon = Icons.Outlined.Security,
                title = "Do Not Disturb Control",
                subtitle = if (dndGranted) "Granted" else "Optional: toggle phone DND from Windows",
                granted = dndGranted,
                onClick = { context.startActivity(Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS)) }
            )
        }

        item {
            NexCard(padding = 15.dp) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconTile(Icons.Outlined.Smartphone, p.accentSecondary)
                    Spacer(Modifier.width(10.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            "${oem.manufacturerGroup} (${oem.skinName})",
                            fontWeight = FontWeight.Bold,
                            color = p.accentSecondary,
                            fontSize = 13.sp
                        )
                        Text("OEM battery guidance", fontSize = 10.sp, color = p.textMuted)
                    }
                }
                Spacer(Modifier.height(9.dp))
                Text(oem.batteryInstructions, fontSize = 12.sp, color = p.textSecondary)
                if (oem.mirroringExtraNote != null) {
                    Spacer(Modifier.height(8.dp))
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(10.dp))
                            .background(Color(0xFFF59E0B).copy(alpha = 0.10f))
                            .padding(10.dp)
                    ) {
                        Text(oem.mirroringExtraNote, fontSize = 11.sp, color = Color(0xFFF59E0B))
                    }
                }
            }
        }

        item { Spacer(Modifier.height(4.dp)) }
    }
}

@Composable
private fun PermissionRowCard(
    icon: ImageVector,
    title: String,
    subtitle: String,
    granted: Boolean,
    onClick: () -> Unit
) {
    val p = LocalNexPalette.current
    val statusColor = if (granted) Color(0xFF22C55E) else p.textMuted
    NexCard(
        modifier = Modifier.clickable(onClick = onClick),
        padding = 14.dp,
        borderColor = if (granted) Color(0xFF22C55E).copy(alpha = 0.25f) else p.border
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            IconTile(icon, if (granted) Color(0xFF22C55E) else p.accent, size = 38.dp)
            Spacer(Modifier.width(11.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(title, fontWeight = FontWeight.SemiBold, fontSize = 13.sp, color = p.textPrimary)
                Text(subtitle, fontSize = 10.5.sp, color = p.textSecondary)
            }
            Icon(
                if (granted) Icons.Outlined.CheckCircle else Icons.Outlined.RadioButtonUnchecked,
                contentDescription = null,
                tint = statusColor,
                modifier = Modifier.size(19.dp)
            )
            Icon(Icons.Outlined.ChevronRight, contentDescription = null, tint = p.textMuted, modifier = Modifier.size(16.dp))
        }
    }
}

// ============================================================================
//  SECURITY TAB
// ============================================================================

@Composable
private fun SecurityAndTrustedTab(serviceRef: NexLinkConnectionService?) {
    val p = LocalNexPalette.current
    var refreshTick by remember { mutableIntStateOf(0) }
    val pcs = remember(serviceRef, refreshTick) { serviceRef?.database?.getTrustedPcs() ?: emptyList() }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item {
            NexCard(borderColor = Color(0xFF22C55E).copy(alpha = 0.3f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconTile(Icons.Outlined.Security, Color(0xFF22C55E))
                    Spacer(Modifier.width(11.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("This Phone's Identity", fontWeight = FontWeight.SemiBold, fontSize = 15.sp, color = p.textPrimary)
                        Text("Local-first • keys never leave the device", fontSize = 10.5.sp, color = p.textMuted)
                    }
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(20.dp))
                            .background(Color(0xFF22C55E).copy(alpha = 0.13f))
                            .padding(horizontal = 9.dp, vertical = 4.dp)
                    ) {
                        Text("ECDSA P-256", fontSize = 7.5.sp, fontWeight = FontWeight.Bold, color = Color(0xFF22C55E))
                    }
                }
                Spacer(Modifier.height(11.dp))
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(11.dp))
                        .background(p.surfaceVariant)
                        .padding(11.dp)
                ) {
                    Text(
                        serviceRef?.identity?.certFingerprint ?: "Initializing...",
                        fontSize = 10.sp,
                        fontFamily = FontFamily.Monospace,
                        color = p.textSecondary,
                        lineHeight = 15.sp
                    )
                }
            }
        }

        item {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column {
                    Text("Trusted Windows PCs", fontWeight = FontWeight.SemiBold, fontSize = 15.sp, color = p.textPrimary)
                    Text("${pcs.size} paired certificate${if (pcs.size == 1) "" else "s"}", fontSize = 10.sp, color = p.textMuted)
                }
                Icon(Icons.Outlined.Computer, contentDescription = null, tint = p.accent, modifier = Modifier.size(19.dp))
            }
        }

        if (pcs.isEmpty()) {
            item {
                NexCard(padding = 14.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        IconTile(Icons.Outlined.Computer, p.textMuted, size = 34.dp)
                        Spacer(Modifier.width(10.dp))
                        Text(
                            "No trusted PCs yet. Pair from the Bridge tab and approve the 6-digit SAS code.",
                            fontSize = 12.sp,
                            color = p.textSecondary
                        )
                    }
                }
            }
        }

        items(pcs) { pc ->
            NexCard(padding = 14.dp) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconTile(Icons.Outlined.Computer, p.accent, size = 38.dp)
                    Spacer(Modifier.width(10.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text(pc.deviceName, fontWeight = FontWeight.SemiBold, fontSize = 13.5.sp, color = p.textPrimary)
                        Text(pc.lastHost, fontSize = 11.sp, color = p.textMuted)
                        Text(
                            "Cert: ${pc.certFingerprint.take(22)}...",
                            fontSize = 9.5.sp,
                            fontFamily = FontFamily.Monospace,
                            color = p.textMuted
                        )
                    }
                    TextButton(onClick = {
                        serviceRef?.let { svc ->
                            svc.database.removeTrustedPc(pc.deviceId)
                            if (svc.transport.connectedPc.value?.deviceId == pc.deviceId) {
                                svc.transport.disconnectCurrentPc()
                            }
                        }
                        refreshTick++
                    }) {
                        Icon(Icons.Outlined.DeleteOutline, contentDescription = "Revoke", tint = Color(0xFFEF4444), modifier = Modifier.size(17.dp))
                        Spacer(Modifier.width(4.dp))
                        Text("Revoke", color = Color(0xFFEF4444), fontSize = 11.sp)
                    }
                }
            }
        }

        item { Spacer(Modifier.height(4.dp)) }
    }
}

// ============================================================================
//  THEMES TAB
// ============================================================================

@Composable
private fun ThemesTab(
    activeThemeId: String,
    accentBrush: Brush,
    rgbBrush: Brush,
    onSelectTheme: (String) -> Unit
) {
    val p = LocalNexPalette.current
    val current = NexThemes.firstOrNull { it.id == activeThemeId } ?: NexThemes.first()
    // Keep the GAMING preview animating even when a static theme is active.
    val previewRgbBrush = if (p.isRgb) rgbBrush else rememberRgbBrush(active = true)

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item {
            NexCard(borderColor = p.accent.copy(alpha = 0.4f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconTile(Icons.Outlined.Palette, p.accent)
                    Spacer(Modifier.width(11.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Theme Studio", fontWeight = FontWeight.SemiBold, fontSize = 15.sp, color = p.textPrimary)
                        Text("${NexThemes.size} engineered identities • saved on this phone", fontSize = 10.5.sp, color = p.textMuted)
                    }
                }

                Spacer(Modifier.height(15.dp))
                Text(
                    current.name,
                    fontSize = 27.sp,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = 1.sp,
                    color = p.textPrimary
                )
                Text(current.tagline, fontSize = 12.sp, color = p.textSecondary, lineHeight = 17.sp)
                Spacer(Modifier.height(13.dp))
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(12.dp)
                        .clip(RoundedCornerShape(6.dp))
                        .background(accentBrush)
                )
                Spacer(Modifier.height(11.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    ColorDot(p.accent)
                    Spacer(Modifier.width(6.dp))
                    ColorDot(p.accentSecondary)
                    Spacer(Modifier.width(6.dp))
                    ColorDot(p.textSecondary)
                    Spacer(Modifier.width(10.dp))
                    Text(
                        when {
                            p.isRgb -> "Animated RGB light engine"
                            p.isDark -> "Dark workspace"
                            else -> "Light workspace"
                        },
                        fontSize = 10.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = p.textMuted
                    )
                }
            }
        }

        items(NexThemes.chunked(2)) { row ->
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                row.forEach { theme ->
                    ThemeCard(
                        theme = theme,
                        selected = theme.id == activeThemeId,
                        rgbBrush = previewRgbBrush,
                        modifier = Modifier.weight(1f),
                        onClick = { onSelectTheme(theme.id) }
                    )
                }
                if (row.size == 1) {
                    Spacer(Modifier.weight(1f))
                }
            }
        }

        item {
            NexCard(padding = 14.dp) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Outlined.Info, contentDescription = null, tint = p.accent, modifier = Modifier.size(17.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(
                        "Themes apply instantly across the entire app. GAMING RGB animates a real spectrum, not a static gradient.",
                        fontSize = 11.sp,
                        color = p.textSecondary,
                        lineHeight = 16.sp
                    )
                }
            }
        }

        item { Spacer(Modifier.height(4.dp)) }
    }
}

@Composable
private fun ColorDot(color: Color) {
    Box(Modifier.size(12.dp).clip(CircleShape).background(color).border(1.dp, Color.White.copy(alpha = 0.18f), CircleShape))
}

@Composable
private fun ThemeCard(
    theme: NexTheme,
    selected: Boolean,
    rgbBrush: Brush,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    val p = LocalNexPalette.current
    val badge = when {
        theme.isRgb -> "LIVE RGB"
        theme.isDark -> "DARK"
        else -> "LIGHT"
    }

    Column(
        modifier = modifier
            .clip(RoundedCornerShape(16.dp))
            .background(p.surface)
            .border(
                width = if (selected) 1.6.dp else 1.dp,
                color = if (selected) theme.accent else p.border,
                shape = RoundedCornerShape(16.dp)
            )
            .clickable(onClick = onClick)
            .padding(9.dp)
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(84.dp)
                .clip(RoundedCornerShape(11.dp))
                .background(theme.background)
        ) {
            Row(modifier = Modifier.fillMaxSize()) {
                Column(
                    modifier = Modifier
                        .width(32.dp)
                        .fillMaxHeight()
                        .background(theme.surfaceVariant)
                        .padding(7.dp),
                    verticalArrangement = Arrangement.spacedBy(5.dp)
                ) {
                    Box(Modifier.size(11.dp).clip(CircleShape).background(theme.accent))
                    Box(Modifier.width(15.dp).height(3.dp).clip(RoundedCornerShape(2.dp)).background(theme.textMuted.copy(alpha = 0.45f)))
                    Box(Modifier.width(11.dp).height(3.dp).clip(RoundedCornerShape(2.dp)).background(theme.textMuted.copy(alpha = 0.35f)))
                    Box(Modifier.width(13.dp).height(3.dp).clip(RoundedCornerShape(2.dp)).background(theme.textMuted.copy(alpha = 0.35f)))
                }
                Column(
                    modifier = Modifier
                        .weight(1f)
                        .padding(9.dp),
                    verticalArrangement = Arrangement.spacedBy(5.dp)
                ) {
                    val barBrush = if (theme.isRgb) rgbBrush else Brush.linearGradient(listOf(theme.accent, theme.accentSecondary))
                    Box(
                        modifier = Modifier
                            .width(56.dp)
                            .height(7.dp)
                            .clip(RoundedCornerShape(4.dp))
                            .background(barBrush)
                    )
                    Box(Modifier.fillMaxWidth(0.78f).height(4.dp).clip(RoundedCornerShape(2.dp)).background(theme.textMuted.copy(alpha = 0.4f)))
                    Box(Modifier.fillMaxWidth(0.56f).height(4.dp).clip(RoundedCornerShape(2.dp)).background(theme.textMuted.copy(alpha = 0.3f)))
                    Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                        Box(
                            modifier = Modifier
                                .weight(1f)
                                .height(18.dp)
                                .clip(RoundedCornerShape(5.dp))
                                .background(theme.surface)
                                .border(1.dp, theme.accent.copy(alpha = 0.5f), RoundedCornerShape(5.dp))
                        )
                        Box(
                            modifier = Modifier
                                .weight(1f)
                                .height(18.dp)
                                .clip(RoundedCornerShape(5.dp))
                                .background(theme.surface)
                                .border(1.dp, theme.accentSecondary.copy(alpha = 0.5f), RoundedCornerShape(5.dp))
                        )
                    }
                }
            }

            Text(
                badge,
                modifier = Modifier
                    .align(Alignment.TopEnd)
                    .padding(6.dp)
                    .clip(RoundedCornerShape(5.dp))
                    .background(Color.Black.copy(alpha = 0.55f))
                    .padding(horizontal = 5.dp, vertical = 2.dp),
                fontSize = 7.sp,
                fontWeight = FontWeight.Bold,
                color = Color.White
            )

            if (selected) {
                Icon(
                    Icons.Outlined.CheckCircle,
                    contentDescription = "Active theme",
                    tint = theme.accent,
                    modifier = Modifier
                        .align(Alignment.TopStart)
                        .padding(6.dp)
                        .size(14.dp)
                )
            }
        }

        Spacer(Modifier.height(8.dp))
        Text(
            theme.name,
            fontSize = 12.sp,
            fontWeight = FontWeight.Bold,
            color = p.textPrimary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
        Text(
            theme.tagline,
            fontSize = 9.5.sp,
            color = p.textMuted,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            lineHeight = 12.sp
        )
    }
}

// ============================================================================
//  QR SCANNER (unchanged logic)
// ============================================================================

@Composable
private fun CameraQrScannerView(onQrCodeDetected: (String) -> Unit) {
    val lifecycleOwner = LocalLifecycleOwner.current
    var emitted by remember { mutableStateOf(false) }

    AndroidView(
        modifier = Modifier.fillMaxSize(),
        factory = { ctx ->
            val previewView = PreviewView(ctx)
            val cameraProviderFuture = ProcessCameraProvider.getInstance(ctx)
            val executor = Executors.newSingleThreadExecutor()
            val reader = MultiFormatReader()

            cameraProviderFuture.addListener({
                val provider = cameraProviderFuture.get()
                val preview = Preview.Builder().build().also {
                    it.setSurfaceProvider(previewView.surfaceProvider)
                }
                val analysis = ImageAnalysis.Builder()
                    .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                    .build()

                analysis.setAnalyzer(executor) { imageProxy: ImageProxy ->
                    if (!emitted) {
                        val decoded = decodeQrFromYuvFrame(reader, imageProxy)
                        if (decoded != null) {
                            emitted = true
                            previewView.post { onQrCodeDetected(decoded) }
                        }
                    }
                    imageProxy.close()
                }

                runCatching {
                    provider.unbindAll()
                    provider.bindToLifecycle(lifecycleOwner, CameraSelector.DEFAULT_BACK_CAMERA, preview, analysis)
                }
            }, ContextCompat.getMainExecutor(ctx))

            previewView
        }
    )
}

private fun decodeQrFromYuvFrame(reader: MultiFormatReader, image: ImageProxy): String? {
    return try {
        val plane = image.planes.firstOrNull() ?: return null
        val buffer = plane.buffer
        val data = ByteArray(buffer.remaining())
        buffer.get(data)
        val source = PlanarYUVLuminanceSource(
            data,
            image.width,
            image.height,
            0,
            0,
            image.width,
            image.height,
            false
        )
        val bitmap = BinaryBitmap(HybridBinarizer(source))
        reader.decodeWithState(bitmap).text
    } catch (_: Exception) {
        null
    } finally {
        reader.reset()
    }
}
