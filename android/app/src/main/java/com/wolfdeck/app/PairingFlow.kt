package com.wolfdeck.app

import android.util.JsonReader
import android.util.JsonToken
import com.wolfdeck.transport.LoopbackClient
import com.wolfdeck.transport.PairingInvitation
import org.json.JSONObject
import java.io.StringReader
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import java.util.UUID
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.time.Instant
import java.security.cert.CertificateException
import javax.net.ssl.SSLException

internal class PairingProblem(val messageId: Int) : Exception()
internal data class PairingOutcome(val status: String, val device: UUID? = null)

internal fun readInvitation(text: String): PairingInvitation =
    try { PairingInvitation.parse(text, Instant.now()) }
    catch (_: PairingInvitation.Expired) { throw PairingProblem(R.string.pair_expired) }
    catch (_: CertificateException) { throw PairingProblem(R.string.pair_tls) }
    catch (_: IllegalArgumentException) { throw PairingProblem(R.string.pair_invalid_qr) }

internal class PairingFlow(private val credentials: PairingCredentials, private val lan: PrivateLan,
    private val showCode: (String) -> Unit) {
    @Volatile private var client: LoopbackClient? = null
    @Volatile private var cancelled = false

    fun cancel() {
        cancelled = true
        client?.close()
    }

    fun run(invitation: PairingInvitation): PairingOutcome {
        val frames = LinkedBlockingQueue<Any>(8)
        if (invitation.address == "127.0.0.1") throw PairingProblem(R.string.pair_loopback)
        val route = lan.manual(invitation.address) ?: throw PairingProblem(R.string.pair_wrong_network)
        val active = try { LoopbackClient(invitation.serverName, route.address,
            invitation.port, invitation.authority, { frames.offer(it) },
            { frames.offer(it) }, { frames.offer(it) }, "/v1/pair",
                LoopbackClient.SocketBinding { socket ->
                    check(lan.allowed(route))
                    route.network.bindSocket(socket)
                }, null) } catch (_: java.security.GeneralSecurityException) {
            throw PairingProblem(R.string.pair_tls)
        } catch (_: java.io.IOException) { throw PairingProblem(R.string.pair_unreachable) }
        client = active
        val token = ByteArray(32).also { SecureRandom().nextBytes(it) }
        try {
            if (cancelled) throw PairingProblem(R.string.pair_interrupted)
            if (!active.connect(5)) {
                val signal = frames.poll(1, TimeUnit.SECONDS)
                if (!lan.allowed(route)) throw PairingProblem(R.string.pair_wrong_network)
                throw PairingProblem(if (signal is Exception) classify(signal) else R.string.pair_unreachable)
            }
            if (cancelled) throw PairingProblem(R.string.pair_interrupted)
            save(invitation, token)
            val verifier = MessageDigest.getInstance("SHA-256").digest(token)
            val payload = JSONObject().put("secret", invitation.secret)
                .put("verifier", Base64.getUrlEncoder().withoutPadding().encodeToString(verifier))
            verifier.fill(0)
            active.send(JSONObject().put("v", 1).put("type", "pair.request")
                .put("id", invitation.id.toString()).put("payload", payload).toString())
            val first = receive(frames, 7, R.string.pair_protocol)
            if (first.type == "pair.result") {
                check(first.id == null && first.payload == mapOf("status" to "unavailable"))
                credentials.discardPending(invitation)
                return PairingOutcome("unavailable")
            }
            val code = first.payload["code"]
            check(first.type == "pair.confirm" && first.id != null &&
                first.payload.size == 1 && code != null && code.matches(Regex("[0-9]{6}")))
            showCode(checkNotNull(code))
            val result = receive(frames, 125, R.string.pair_confirmation_timeout)
            check(result.type == "pair.result" && result.id == first.id &&
                result.payload.keys == setOf("status", "deviceId"))
            val status = checkNotNull(result.payload["status"])
            val device = if (status == "approved") {
                uuid(checkNotNull(result.payload["deviceId"])).also { save(invitation, token, it) }
            } else {
                check(result.payload["deviceId"] == null && status in setOf("cancelled", "expired", "rejected", "storage_error"))
                null
            }
            credentials.discardPending(invitation)
            return PairingOutcome(status, device)
        } finally {
            token.fill(0)
            active.close()
            client = null
        }
    }

    private fun save(invitation: PairingInvitation, token: ByteArray, device: UUID? = null) {
        try { credentials.save(invitation, token, device) }
        catch (_: Exception) { throw PairingProblem(R.string.pair_phone_storage) }
    }

    private fun receive(frames: LinkedBlockingQueue<Any>, seconds: Long, timeout: Int): Frame =
        when (val item = frames.poll(seconds, TimeUnit.SECONDS)) {
            is String -> parse(item)
            is Exception -> throw PairingProblem(classify(item))
            null -> throw PairingProblem(timeout)
            else -> throw PairingProblem(R.string.pair_interrupted)
        }

    private fun classify(error: Exception): Int = when {
        generateSequence<Throwable>(error) { it.cause }.any { it is SSLException || it is CertificateException } -> R.string.pair_tls
        LoopbackClient.rejectedHandshake(error) -> R.string.pair_protocol
        else -> R.string.pair_unreachable
    }

    private data class Frame(val type: String, val id: UUID?, val payload: Map<String, String?>)

    private fun parse(text: String): Frame = JsonReader(StringReader(text)).use { json ->
        val fields = mutableSetOf<String>()
        var type: String? = null
        var id: UUID? = null
        val payload = mutableMapOf<String, String?>()
        json.beginObject()
        while (json.hasNext()) {
            val name = json.nextName()
            check(fields.add(name))
            when (name) {
                "v" -> check(json.peek() == JsonToken.NUMBER && json.nextString() == "1")
                "type" -> type = checkNotNull(stringOrNull(json))
                "id" -> id = stringOrNull(json)?.let(::uuid)
                "payload" -> {
                    json.beginObject()
                    while (json.hasNext()) {
                        val field = json.nextName()
                        check(!payload.containsKey(field) && field in setOf("code", "status", "deviceId"))
                        payload[field] = stringOrNull(json)
                    }
                    json.endObject()
                }
                else -> error("Invalid pairing response")
            }
        }
        json.endObject()
        check(fields == setOf("v", "type", "id", "payload") && json.peek() == JsonToken.END_DOCUMENT)
        Frame(checkNotNull(type), id, payload)
    }

    private fun stringOrNull(json: JsonReader): String? =
        if (json.peek() == JsonToken.NULL) { json.nextNull(); null }
        else { check(json.peek() == JsonToken.STRING); json.nextString() }

    private fun uuid(value: String): UUID = UUID.fromString(value).also {
        check(it.toString() == value && value != "00000000-0000-0000-0000-000000000000")
    }
}
