package com.wolfdeck.app

import android.content.Context
import android.util.AtomicFile
import com.wolfdeck.transport.LoopbackClient
import java.io.BufferedInputStream
import java.io.File
import java.io.InputStream
import java.security.MessageDigest
import java.util.Base64

internal class MediaCache(context: Context) {
    private val directory = File(context.cacheDir, "deck-assets")
    companion object {
        const val LIMIT = 8 * 1024 * 1024
        private val idPattern = Regex("[0-9a-f]{64}\\.(png|jpg|webp|svg|gif|mp4|webm)")
        private val lock = Any()
        fun validId(id: String): Boolean = idPattern.matches(id)
    }

    fun file(id: String, device: PairingCredentials.Device?, route: PrivateLan.Route?,
        lan: PrivateLan): File? = synchronized(lock) {
        if (!validId(id)) return@synchronized null
        val target = File(directory, id)
        if (target.isFile && target.length() in 1..LIMIT.toLong()) {
            target.setLastModified(System.currentTimeMillis())
            return@synchronized target
        }
        if (device == null || route == null || !lan.allowed(route)) return@synchronized null
        check(directory.isDirectory || directory.mkdirs())
        val bearer = device.bearer.copyOf()
        try {
            val header = Base64.getUrlEncoder().withoutPadding().encodeToString(bearer)
            LoopbackClient.openPinned(device.host, route.address, 47439, device.authority) {
                check(lan.allowed(route))
                route.network.bindSocket(it)
            }.use { socket ->
                val request = "GET /v1/assets/$id HTTP/1.1\r\nHost: ${device.host}:47439\r\n" +
                    "X-WolfDeck-Device: ${device.id}\r\nAuthorization: Bearer $header\r\nConnection: close\r\n\r\n"
                socket.outputStream.write(request.toByteArray(Charsets.US_ASCII))
                socket.outputStream.flush()
                val input = BufferedInputStream(socket.inputStream)
                if (!line(input).startsWith("HTTP/1.1 200 ")) return@synchronized null
                val headers = mutableMapOf<String, String>()
                for (i in 0..24) {
                    val item = line(input)
                    if (item.isEmpty()) break
                    check(i < 24 && ':' in item)
                    val key = item.substringBefore(':').lowercase(java.util.Locale.ROOT)
                    check(headers.put(key, item.substringAfter(':').trim()) == null)
                }
                check(headers["transfer-encoding"] == null)
                val length = headers["content-length"]?.toIntOrNull() ?: return@synchronized null
                check(length in 1..LIMIT)
                val sha = MessageDigest.getInstance("SHA-256")
                val writer = AtomicFile(target)
                val stream = writer.startWrite()
                try {
                    var remaining = length
                    val buffer = ByteArray(32 * 1024)
                    val end = android.os.SystemClock.elapsedRealtime() + 25_000
                    while (remaining > 0) {
                        check(android.os.SystemClock.elapsedRealtime() < end)
                        val read = input.read(buffer, 0, minOf(remaining, buffer.size))
                        check(read > 0)
                        stream.write(buffer, 0, read)
                        sha.update(buffer, 0, read)
                        remaining -= read
                    }
                    val actual = sha.digest().joinToString("") { "%02x".format(it.toInt() and 255) }
                    check(actual == id.substringBefore('.'))
                    writer.finishWrite(stream)
                } catch (error: Exception) {
                    writer.failWrite(stream)
                    throw error
                }
            }
            prune(target)
            target.takeIf { it.isFile }
        } catch (_: Exception) { null }
        finally { bearer.fill(0) }
    }

    private fun prune(current: File) {
        val files = directory.listFiles { file -> validId(file.name) }?.sortedBy { it.lastModified() } ?: return
        var total = files.sumOf { it.length() }
        for (file in files) {
            if (total <= 64L * 1024 * 1024) break
            if (file != current) {
                val length = file.length()
                if (file.delete()) total -= length
            }
        }
    }

    private fun line(input: InputStream): String {
        val bytes = java.io.ByteArrayOutputStream()
        while (bytes.size() < 1024) {
            val next = input.read()
            if (next == 13) {
                check(input.read() == 10)
                return bytes.toString("US-ASCII")
            }
            check(next in 32..126)
            bytes.write(next)
        }
        error("Oversized response header")
    }
}
