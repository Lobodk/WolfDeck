package com.wolfdeck.app

import com.wolfdeck.transport.LoopbackClient
import org.json.JSONObject
import java.util.Base64
import java.util.UUID
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.ThreadLocalRandom
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import java.io.File
import javax.net.ssl.SSLException
import java.security.cert.CertificateException

internal class SessionConnection(private val credentials: PairingCredentials, private val lan: PrivateLan,
    private val status: (Int) -> Unit, private val boardChanged: (DeckState?) -> Unit) {
    @Volatile private var client: LoopbackClient? = null
    @Volatile private var stopped = false
    @Volatile private var ready = false
    private val pulse = AtomicBoolean()
    private data class Press(val id: UUID, val long: Boolean, val revision: String)
    private val press = AtomicReference<Press?>()
    private data class KeyHold(val button: UUID, val touch: UUID, val revision: String)
    private val keyHold = AtomicReference<KeyHold?>()
    private data class Navigation(val previous: Boolean, val revision: String)
    private val navigation = AtomicReference<Navigation?>()
    private data class Selection(val kind: String, val value: String, val revision: String)
    private val selection = AtomicReference<Selection?>()
    @Volatile private var assetRoute: PrivateLan.Route? = null
    @Volatile private var assetDevice: PairingCredentials.Device? = null

    fun stop() {
        stopped = true
        pulse.set(false)
        press.set(null)
        keyHold.set(null)
        navigation.set(null)
        selection.set(null)
        client?.close()
    }

    fun simulate() {
        if (ready && !stopped) pulse.set(true)
    }

    fun press(id: UUID, long: Boolean, revision: String) {
        if (ready && !stopped) press.compareAndSet(null, Press(id, long, revision))
    }

    fun hold(id: UUID, touch: UUID, down: Boolean, revision: String) {
        if (down) {
            if (ready && !stopped) keyHold.compareAndSet(null, KeyHold(id, touch, revision))
        } else {
            val current = keyHold.get()
            if (current?.touch == touch) keyHold.compareAndSet(current, null)
        }
    }

    fun navigate(previous: Boolean, revision: String) {
        if (ready && !stopped) navigation.compareAndSet(null, Navigation(previous, revision))
    }

    fun select(kind: String, value: String, revision: String) {
        if (ready && !stopped && selection.compareAndSet(null, Selection(kind, value, revision))) {
            keyHold.set(null)
            press.set(null)
            navigation.set(null)
        }
    }

    fun asset(cache: MediaCache, id: String): File? = cache.file(id, assetDevice, assetRoute, lan)

    fun run(manual: String, preferred: UUID? = null) {
        val device = try { credentials.load(preferred) } catch (_: Exception) { null }
        if (device == null) {
            status(R.string.lan_no_device)
            return
        }
        try {
            var delay = 1000L
            var last = device.address
            var discoveryFirst = false
            while (!stopped) {
                pulse.set(false)
                status(R.string.lan_connecting)
                val route = if (manual.isNotBlank()) lan.manual(manual) else
                    if (discoveryFirst) discover(device.host) ?: lan.manual(last)
                    else lan.manual(last) ?: discover(device.host)
                if (manual.isNotBlank() && route == null) {
                    status(R.string.lan_private_required)
                    return
                }
                if (route != null && !stopped) {
                    val result = connect(device, route) {
                        last = route.address.hostAddress ?: last
                        delay = 1000L
                    }
                    if (!result) {
                        status(R.string.lan_denied)
                        return
                    }
                }
                if (!stopped) {
                    discoveryFirst = true
                    Thread.sleep(delay + ThreadLocalRandom.current().nextLong(250))
                    delay = (delay * 2).coerceAtMost(30_000)
                }
            }
        } finally { device.bearer.fill(0) }
    }

    private fun discover(host: String) = try { lan.discover(host) } catch (_: Exception) { null }

    private data class Closed(val code: Int)

    private fun connect(device: PairingCredentials.Device, route: PrivateLan.Route, onReady: () -> Unit): Boolean {
        val events = LinkedBlockingQueue<Any>(8)
        val headers = mapOf("X-WolfDeck-Device" to device.id.toString(), "Authorization" to
            ("Bearer " + Base64.getUrlEncoder().withoutPadding().encodeToString(device.bearer)))
        try {
            val active = LoopbackClient(device.host, route.address, 47439, device.authority,
                { events.offer(it) }, { events.offer(it) }, { events.offer(Closed(it)) }, "/v1/session",
                LoopbackClient.SocketBinding { socket ->
                    check(lan.allowed(route))
                    route.network.bindSocket(socket)
                }, headers)
            client = active
            if (stopped) return true
            val opened = active.connect(5)
            val first = events.poll(if (opened) 5 else 1, TimeUnit.SECONDS)
            if (first !is String) return retry(first)
            val welcome = JSONObject(first)
            check(welcome.getInt("v") == 1 && welcome.getString("type") == "session.ready" && welcome.getLong("seq") == 1L)
            val sessionId = UUID.fromString(welcome.getString("sessionId")).toString()
            ready = true
            assetDevice = device
            assetRoute = route
            onReady()
            status(R.string.lan_connected)
            var sequence = 0L
            var view: DeckState? = null
            var sentHold: KeyHold? = null
            var renewAt = 0L
            var legacy = welcome.optJSONObject("payload")?.optBoolean("board") != true
            while (!stopped && lan.allowed(route)) {
                val desired = keyHold.get()
                val phase = when {
                    legacy -> null
                    sentHold != null && sentHold != desired -> "end"
                    sentHold == null && desired != null -> "start"
                    sentHold != null && android.os.SystemClock.elapsedRealtime() >= renewAt -> "renew"
                    else -> null
                }
                val operationHold = if (phase == "start") desired else sentHold
                val choice = if (phase == null && view?.profiles?.isNotEmpty() == true) selection.getAndSet(null) else null
                val simulate = phase == null && choice == null && pulse.getAndSet(false)
                val action = if (phase == null && choice == null && !simulate) press.getAndSet(null) else null
                val page = if (phase != null || choice != null || simulate || action != null) null else navigation.getAndSet(null)
                val id = UUID.randomUUID().toString()
                val type = when {
                    phase != null -> "board.key"
                    choice != null -> "board.select"
                    simulate -> "sim.pulse"
                    action != null && !legacy -> "board.press"
                    page != null && !legacy -> "board.navigate"
                    !legacy -> "board.get"
                    else -> "session.ping"
                }
                val body = when (type) {
                    "board.key" -> checkNotNull(operationHold).let {
                        JSONObject().put("button", it.button.toString()).put("touch", it.touch.toString())
                            .put("revision", it.revision).put("phase", phase)
                    }
                    "board.press" -> JSONObject().put("button", checkNotNull(action).id.toString())
                        .put("gesture", if (action.long) "hold" else "tap").put("revision", action.revision)
                    "board.get" -> JSONObject().put("revision", view?.revision ?: "")
                    "board.navigate" -> checkNotNull(page).let {
                        JSONObject().put("direction", if (it.previous) "previous" else "next").put("revision", it.revision)
                    }
                    "board.select" -> checkNotNull(choice).let {
                        JSONObject().put("kind", it.kind).put("value", it.value).put("revision", it.revision)
                    }
                    else -> JSONObject()
                }
                active.send(JSONObject().put("v", 1).put("type", type)
                    .put("id", id).put("sessionId", sessionId).put("seq", ++sequence)
                    .put("operationId", if (simulate || type == "board.press" || type == "board.navigate" || type == "board.select" ||
                        phase == "start" || phase == "end") UUID.randomUUID().toString() else JSONObject.NULL)
                    .put("payload", body).toString())
                val event = events.poll(5, TimeUnit.SECONDS)
                if (event !is String) return retry(event)
                val ack = JSONObject(event)
                check(ack.getInt("v") == 1 && ack.getString("type") == "session.ack" &&
                    ack.getString("sessionId") == sessionId && ack.getLong("seq") == sequence + 1 &&
                    ack.getString("id") == id)
                if (simulate && ack.getJSONObject("payload").getString("status") == "ok")
                    status(R.string.lan_ack)
                val result = ack.getJSONObject("payload")
                if (phase != null) {
                    val ok = result.getString("status") == "ok"
                    sentHold = if (ok && phase != "end") operationHold else null
                    renewAt = android.os.SystemClock.elapsedRealtime() + 350
                    if (!ok) {
                        keyHold.compareAndSet(operationHold, null)
                        status(R.string.deck_action_failed)
                    }
                    continue
                }
                if (type == "board.select") {
                    if (result.getString("status") != "ok") status(R.string.deck_selection_failed)
                    else status(R.string.lan_connected)
                    continue
                }
                if (type == "board.get") {
                    when (result.getString("status")) {
                        "board" -> {
                            view = DeckState.read(result, view)
                            boardChanged(view)
                        }
                        "unavailable" -> legacy = true
                    }
                } else if (type in setOf("board.press", "board.navigate") && result.getString("status") in setOf("denied", "failed", "busy"))
                    status(R.string.deck_action_failed)
                if (type != "board.press" && type != "board.navigate") {
                    val deadline = android.os.SystemClock.elapsedRealtime() + if (legacy) 2000 else 850
                    while (!stopped && press.get() == null && navigation.get() == null && selection.get() == null && !pulse.get() &&
                        keyHold.get() == sentHold && android.os.SystemClock.elapsedRealtime() < deadline &&
                        (sentHold == null || android.os.SystemClock.elapsedRealtime() < renewAt)) {
                        val early = events.poll(40, TimeUnit.MILLISECONDS)
                        if (early != null) return retry(early)
                    }
                }
            }
            return true
        } catch (_: InterruptedException) {
            Thread.currentThread().interrupt()
            return false
        } catch (error: Exception) {
            return retry(error)
        } finally {
            ready = false
            pulse.set(false)
            press.set(null)
            keyHold.set(null)
            navigation.set(null)
            selection.set(null)
            assetRoute = null
            assetDevice = null
            boardChanged(null)
            client?.close()
            client = null
        }
    }

    private fun retry(event: Any?): Boolean = when (event) {
        is SSLException, is CertificateException -> false
        is Exception -> !LoopbackClient.rejectedHandshake(event)
        is Closed -> event.code != 1008
        else -> true
    }
}
