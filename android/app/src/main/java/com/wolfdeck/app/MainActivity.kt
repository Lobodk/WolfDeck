package com.wolfdeck.app

import android.os.Bundle
import androidx.compose.foundation.selection.selectable
import android.Manifest
import android.content.pm.PackageManager
import android.content.pm.ActivityInfo
import android.view.WindowManager
import android.view.MotionEvent
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.SystemBarStyle
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Image
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Button
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.Switch
import androidx.compose.material3.Slider
import androidx.compose.material3.TextButton
import androidx.compose.foundation.layout.Row
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import java.util.UUID
import java.util.concurrent.Executors

class MainActivity : ComponentActivity() {
    private val worker = Executors.newSingleThreadExecutor()
    private val connections = Executors.newSingleThreadExecutor()
    private val lan by lazy { PrivateLan(applicationContext) }
    private val cache by lazy { MediaCache(applicationContext) }
    private val preferences by lazy { getSharedPreferences("deck-display", MODE_PRIVATE) }
    private val board = mutableStateOf<DeckState?>(null)
    private val showDevices = mutableStateOf(false)
    private val showSettings = mutableStateOf(false)
    private val keepScreen = mutableStateOf(true)
    private val immersive = mutableStateOf(false)
    private val orientation = mutableStateOf(2)
    private val idle = mutableStateOf(0)
    private val fps = mutableStateOf(30)
    private val dimmer = android.os.Handler(android.os.Looper.getMainLooper())
    private var dimmed = false
    private var wakingTouch = false
    private val dim = Runnable {
        if (foreground && idle.value > 0) {
            window.attributes = window.attributes.apply { screenBrightness = 0.18f }
            dimmed = true
        }
    }
    private val status = mutableStateOf(R.string.pair_scan_help)
    private val networkStatus = mutableStateOf(R.string.lan_help)
    private val manual = mutableStateOf("")
    private val running = mutableStateOf(false)
    private var connection: SessionConnection? = null
    private val code = mutableStateOf<String?>(null)
    private val busy = mutableStateOf(false)
    @Volatile private var flow: PairingFlow? = null
    @Volatile private var stopped = false
    private val scanning = mutableStateOf(false)
    private var scanner: QrScanner? = null
    @Volatile private var foreground = false
    private var pairingGeneration = 0
    private val camera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted && foreground) scanning.value = true
        else if (!granted) status.value = R.string.pair_camera_permission
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val bars = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT)
        enableEdgeToEdge(statusBarStyle = bars, navigationBarStyle = bars)
        keepScreen.value = preferences.getBoolean("awake", true)
        immersive.value = preferences.getBoolean("immersive", false)
        orientation.value = preferences.getInt("orientation", 2).coerceIn(0, 2)
        idle.value = preferences.getInt("idle", 0).coerceIn(0, 180)
        fps.value = preferences.getInt("fps", 30).coerceIn(15, 60)
        applyOrientation()
        setContent {
            val deckVisible = board.value != null && !showDevices.value && !showSettings.value && !scanning.value
            androidx.compose.runtime.LaunchedEffect(deckVisible, immersive.value) { applySystemBars() }
            if (scanning.value) {
                BackHandler { stopScan() }
                MaterialTheme(colorScheme = WolfDeckColors) {
                    Surface(modifier = Modifier.fillMaxSize()) {
                        Column(Modifier.windowInsetsPadding(WindowInsets.safeDrawing).padding(16.dp)) {
                            Text(stringResource(R.string.pair_scan_help))
                            Box(Modifier.weight(1f).fillMaxWidth().background(Color.Black)) {
                                AndroidView(factory = { context ->
                                    QrScanner(context, ::readQr, {
                                        stopScan()
                                        status.value = R.string.pair_camera_failed
                                    }).also { scanner = it }.view
                                }, modifier = Modifier.fillMaxSize(),
                                    onRelease = { scanner?.close(); scanner = null }, update = {})
                                Canvas(Modifier.fillMaxSize()) {
                                    val edge = size.minDimension * 0.76f
                                    drawRect(Color(0xFF22D3EE), Offset((size.width - edge) / 2, (size.height - edge) / 2),
                                        Size(edge, edge), style = Stroke(width = 2.dp.toPx()))
                                }
                            }
                            Button(onClick = ::stopScan) { Text(stringResource(R.string.pair_cancel_scan)) }
                        }
                    }
                }
            } else if (showSettings.value) {
                MaterialTheme(colorScheme = WolfDeckColors) {
                    ScreenSettings(keepScreen.value, immersive.value, orientation.value, idle.value, fps.value,
                        keep = { keepScreen.value = it; saveDisplay() },
                        immersiveChanged = { immersive.value = it; saveDisplay() },
                        rotate = { orientation.value = it; saveDisplay(); applyOrientation() },
                        dim = { idle.value = it; saveDisplay() },
                        rate = { fps.value = it; saveDisplay() }, back = { showSettings.value = false })
                }
            } else {
                val deck = board.value
                if (deck != null && !showDevices.value) {
                    MaterialTheme(colorScheme = WolfDeckColors) {
                        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                            Box(Modifier.windowInsetsPadding(WindowInsets.safeDrawing)) {
                                DeckScreen(deck, networkStatus.value, fps.value,
                                    asset = { connection?.asset(cache, it) ?: cache.file(it, null, null, lan) },
                                    press = { tile, long -> connection?.press(tile.id, long, deck.revision) },
                                    navigate = { previous -> connection?.navigate(previous, deck.revision) },
                                      settings = { showSettings.value = true }, devices = { showDevices.value = true },
                                    hold = { tile, touch, down -> connection?.hold(tile.id, touch, down, deck.revision) },
                                    select = { kind, value -> connection?.select(kind, value, deck.revision) })
                            }
                        }
                    }
                } else WolfDeckScreen(status.value, code.value, busy.value, ::startScan, manual.value,
                    { manual.value = it.take(15) }, networkStatus.value, running.value, ::toggleConnection,
                    { connection?.simulate() }, { showSettings.value = true },
                    if (deck != null) ({ showDevices.value = false }) else null)
            }
        }
    }

    private fun toggleConnection() {
        if (connection != null) {
            preferences.edit().putBoolean("reconnect", false).apply()
            connection?.stop()
            return
        }
        preferences.edit().putBoolean("reconnect", true).apply()
        connect(manual.value.trim())
    }

    private fun connect(selected: String, preferred: UUID? = null) {
        if (connection != null || stopped || !foreground) return
        val current = SessionConnection(PairingCredentials(applicationContext), lan,
            status = { message -> runOnUiThread { if (!stopped) networkStatus.value = message } },
            boardChanged = { snapshot ->
                runOnUiThread {
                    if (!stopped) board.value = snapshot
                }
            })
        connection = current
        running.value = true
        connections.execute {
            try { current.run(selected, preferred) }
            catch (_: InterruptedException) { Thread.currentThread().interrupt() }
            finally {
                runOnUiThread {
                    if (!stopped && connection === current) {
                        connection = null
                        running.value = false
                        if (networkStatus.value in setOf(R.string.lan_connecting, R.string.lan_connected, R.string.lan_ack))
                            networkStatus.value = R.string.lan_disconnected
                    }
                }
            }
        }
    }

    private fun startScan() {
        if (busy.value || running.value || !foreground) return
        code.value = null
        status.value = R.string.pair_scan_help
        if (checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED)
            scanning.value = true
        else camera.launch(Manifest.permission.CAMERA)
    }

    private fun stopScan() {
        scanner?.close()
        scanning.value = false
    }

    private fun readQr(text: String) {
        if (!scanning.value || busy.value || !foreground) return
        stopScan()
        busy.value = true
        status.value = R.string.pair_validating
        val generation = ++pairingGeneration
        worker.execute {
            var message = R.string.pair_protocol
            var pairedDevice: UUID? = null
            try {
                val invitation = readInvitation(text)
                val pairing = PairingFlow(PairingCredentials(applicationContext), lan) { value ->
                    runOnUiThread {
                        if (!stopped && generation == pairingGeneration) {
                            code.value = value
                            status.value = R.string.pair_compare
                        }
                    }
                }
                flow = pairing
                if (!stopped && foreground) {
                    val result = pairing.run(invitation)
                    message = when (result.status) {
                    "approved" -> { pairedDevice = result.device; R.string.pair_done }
                    "rejected" -> R.string.pair_denied
                    "expired" -> R.string.pair_expired
                    "storage_error" -> R.string.pair_host_storage
                    "unavailable" -> R.string.pair_unavailable
                    else -> R.string.pair_interrupted
                    }
                }
            } catch (problem: PairingProblem) {
                message = problem.messageId
            } catch (_: InterruptedException) {
                Thread.currentThread().interrupt()
            } catch (_: Exception) {
                // Raw QR contents, errors and credentials stay out of logs.
            } finally {
                flow = null
                runOnUiThread {
                    if (!stopped && generation == pairingGeneration) {
                        status.value = message
                        code.value = null
                        busy.value = false
                        // Keep discovery enabled so the initial address is still recoverable after DHCP.
                        pairedDevice?.let {
                            preferences.edit().putBoolean("reconnect", true).apply()
                            showDevices.value = false
                            connect("", it)
                        }
                    }
                }
            }
        }
    }

    override fun onDestroy() {
        stopped = true
        flow?.cancel()
        worker.shutdownNow()
        connection?.stop()
        board.value = null
        connections.shutdownNow()
        super.onDestroy()
    }

    override fun onStop() {
        foreground = false
        pairingGeneration++
        stopScan()
        if (busy.value) status.value = R.string.pair_interrupted
        busy.value = false
        flow?.cancel()
        connection?.stop()
        dimmer.removeCallbacks(dim)
        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        window.attributes = window.attributes.apply { screenBrightness = -1f }
        super.onStop()
    }

    override fun onStart() {
        super.onStart()
        foreground = true
        applyDisplay()
        if (preferences.getBoolean("reconnect", false)) connect("")
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus && foreground) applyDisplay()
    }

    override fun onUserInteraction() {
        super.onUserInteraction()
        refreshIdle()
    }

    override fun dispatchTouchEvent(event: MotionEvent): Boolean {
        if (event.actionMasked == MotionEvent.ACTION_DOWN && dimmed) {
            wakingTouch = true
            refreshIdle()
        }
        if (!wakingTouch) return super.dispatchTouchEvent(event)
        if (event.actionMasked == MotionEvent.ACTION_UP || event.actionMasked == MotionEvent.ACTION_CANCEL)
            wakingTouch = false
        return true
    }

    private fun saveDisplay() {
        preferences.edit().putBoolean("awake", keepScreen.value).putBoolean("immersive", immersive.value)
            .putInt("orientation", orientation.value).putInt("idle", idle.value).putInt("fps", fps.value).apply()
        applyDisplay()
    }

    private fun applyOrientation() {
        val next = when (orientation.value) {
            1 -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT
            2 -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
            else -> ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR
        }
        if (requestedOrientation != next) requestedOrientation = next
    }

    private fun applyDisplay() {
        if (foreground && keepScreen.value) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        applySystemBars()
        refreshIdle()
    }

    private fun applySystemBars() {
        val controller = WindowCompat.getInsetsController(window, window.decorView)
        controller.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        if (immersive.value && board.value != null && !showDevices.value && !showSettings.value && !scanning.value)
            controller.hide(WindowInsetsCompat.Type.systemBars())
        else controller.show(WindowInsetsCompat.Type.systemBars())
    }

    private fun refreshIdle() {
        dimmer.removeCallbacks(dim)
        dimmed = false
        if (window.attributes.screenBrightness != -1f)
            window.attributes = window.attributes.apply { screenBrightness = -1f }
        if (foreground && idle.value > 0) dimmer.postDelayed(dim, idle.value * 1000L)
    }
}

internal val WolfDeckColors = darkColorScheme(
    primary = Color(0xFF62CBFF),
    onPrimary = Color(0xFF09212A),
    secondary = Color(0xFF22D3EE),
    background = Color(0xFF080F1A),
    surface = Color(0xFF14283C),
    onSurface = Color(0xFFE5F4FF),
    onSurfaceVariant = Color(0xFF94A3B8),
)

@Composable
private fun WolfDeckScreen(status: Int, code: String?, busy: Boolean, capture: () -> Unit,
    manual: String, editManual: (String) -> Unit, networkStatus: Int, running: Boolean,
    toggle: () -> Unit, simulate: () -> Unit, settings: () -> Unit, deck: (() -> Unit)?) {
    MaterialTheme(colorScheme = WolfDeckColors) {
        val advanced = rememberSaveable { mutableStateOf(false) }
        Surface(color = MaterialTheme.colorScheme.background, modifier = Modifier.fillMaxSize()) {
            Box(
                modifier = Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing).padding(24.dp),
                contentAlignment = Alignment.Center,
            ) {
                Surface(shape = RoundedCornerShape(12.dp)) {
                    Column(modifier = Modifier.verticalScroll(rememberScrollState()).padding(24.dp)) {
                        Image(
                            painter = painterResource(R.drawable.wolfdeck_logo),
                            contentDescription = null,
                            modifier = Modifier.size(72.dp),
                        )
                        Text(
                            text = stringResource(R.string.app_name),
                            style = MaterialTheme.typography.headlineMedium,
                            color = MaterialTheme.colorScheme.secondary,
                        )
                        Text(stringResource(status), modifier = Modifier.padding(top = 12.dp))
                        code?.let { Text(it, style = MaterialTheme.typography.headlineLarge,
                            color = MaterialTheme.colorScheme.secondary) }
                        Button(onClick = capture, enabled = !busy, modifier = Modifier.padding(top = 8.dp)) {
                            Text(stringResource(R.string.pair_scan))
                        }
                        if (networkStatus != R.string.lan_help || advanced.value)
                            Text(stringResource(networkStatus), modifier = Modifier.padding(top = 8.dp))
                        TextButton(onClick = { advanced.value = !advanced.value }) {
                            Text(stringResource(if (advanced.value) R.string.lan_hide_advanced else R.string.lan_advanced))
                        }
                        if (advanced.value) {
                            OutlinedTextField(value = manual, onValueChange = editManual, enabled = !running,
                                singleLine = true, label = { Text(stringResource(R.string.lan_address)) })
                            Button(onClick = toggle) {
                                Text(stringResource(if (running) R.string.lan_disconnect else R.string.lan_connect))
                            }
                            Button(onClick = simulate, enabled = running) { Text(stringResource(R.string.lan_simulate)) }
                        }
                        TextButton(onClick = settings) { Text(stringResource(R.string.deck_settings)) }
                        if (deck != null) Button(onClick = deck) { Text(stringResource(R.string.deck_board)) }
                    }
                }
            }
        }
    }
}

@Composable
private fun ScreenSettings(awake: Boolean, immersive: Boolean, orientation: Int, idle: Int, fps: Int,
    keep: (Boolean) -> Unit, immersiveChanged: (Boolean) -> Unit, rotate: (Int) -> Unit,
    dim: (Int) -> Unit, rate: (Int) -> Unit, back: () -> Unit) {
    BackHandler(onBack = back)
    Surface(Modifier.fillMaxSize()) {
        Column(Modifier.windowInsetsPadding(WindowInsets.safeDrawing).verticalScroll(rememberScrollState()).padding(20.dp)) {
            Text(stringResource(R.string.deck_settings), style = MaterialTheme.typography.headlineMedium)
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.deck_awake), Modifier.weight(1f))
                Switch(checked = awake, onCheckedChange = keep)
            }
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.deck_immersive), Modifier.weight(1f))
                Switch(checked = immersive, onCheckedChange = immersiveChanged)
            }
            Text(stringResource(R.string.deck_orientation), modifier = Modifier.padding(top = 12.dp))
            val rotationLabels = listOf(R.string.deck_rotate_auto, R.string.deck_rotate_portrait, R.string.deck_rotate_landscape)
            listOf(2, 1, 0).forEach { index ->
                Row(Modifier.fillMaxWidth().selectable(selected = orientation == index, onClick = { rotate(index) },
                    role = androidx.compose.ui.semantics.Role.RadioButton), verticalAlignment = Alignment.CenterVertically) {
                    androidx.compose.material3.RadioButton(selected = orientation == index, onClick = null,
                        modifier = Modifier.padding(12.dp))
                    Text(stringResource(rotationLabels[index]))
                }
            }
            Text(stringResource(R.string.deck_idle, idle))
            Slider(value = idle.toFloat(), onValueChange = { dim(it.toInt()) }, valueRange = 0f..180f, steps = 5)
            Text(stringResource(R.string.deck_fps, fps))
            Slider(value = fps.toFloat(), onValueChange = { rate(it.toInt()) }, valueRange = 15f..60f, steps = 2)
            AndroidUpdateSettings()
            Button(onClick = back) { Text(stringResource(R.string.deck_board)) }
        }
    }
}
