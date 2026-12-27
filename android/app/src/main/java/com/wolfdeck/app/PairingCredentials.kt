package com.wolfdeck.app

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import com.wolfdeck.transport.PairingInvitation
import org.json.JSONObject
import java.io.File
import java.io.ByteArrayInputStream
import java.security.KeyStore
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.util.Base64
import java.util.UUID
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

internal class PairingCredentials(context: Context) {
    private val directory = File(context.noBackupFilesDir, "pairing")

    companion object { private val gate = Any() }

    fun save(invitation: PairingInvitation, token: ByteArray, device: UUID? = null) = synchronized(gate) {
        check(directory.isDirectory || directory.mkdirs())
        val name = device?.let { "device-$it" } ?: "pending-${invitation.id}"
        val file = AtomicFile(File(directory, name))
        check(!file.baseFile.exists())
        val data = JSONObject()
            .put("v", 1)
            .put("host", invitation.serverName)
            .put("address", invitation.address)
            .put("authority", Base64.getEncoder().encodeToString(invitation.authority.encoded))
            .put("device", device?.toString() ?: JSONObject.NULL)
            .put("token", Base64.getUrlEncoder().withoutPadding().encodeToString(token))
            .toString().toByteArray(Charsets.UTF_8)

        try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, key())
            cipher.updateAAD("WolfDeck/pairing/v1/$name".toByteArray(Charsets.UTF_8))
            val ciphertext = cipher.doFinal(data)
            val stream = file.startWrite()
            try {
                stream.write(cipher.iv.size)
                stream.write(cipher.iv)
                stream.write(ciphertext)
                file.finishWrite(stream)
            } catch (error: Exception) {
                file.failWrite(stream)
                throw error
            }
        } finally {
            data.fill(0)
        }
    }

    fun discardPending(invitation: PairingInvitation) = synchronized(gate) {
        AtomicFile(File(directory, "pending-${invitation.id}")).delete()
    }

    data class Device(val id: UUID, val host: String, val address: String, val authority: X509Certificate, val bearer: ByteArray)

    fun load(device: UUID? = null): Device? = synchronized(gate) {
        val file = if (device != null) File(directory, "device-$device").takeIf { it.isFile } else
            directory.listFiles { item -> item.name.matches(Regex("device-[0-9a-f-]{36}")) }
                ?.maxByOrNull { it.lastModified() }
        if (file == null) return@synchronized null
        val bytes = AtomicFile(file).openRead().use { it.readNBytesCompat(8193) }
        check(bytes.size in 30..8192 && bytes[0].toInt() == 12)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key(create = false), GCMParameterSpec(128, bytes, 1, 12))
        cipher.updateAAD("WolfDeck/pairing/v1/${file.name}".toByteArray(Charsets.UTF_8))
        val plaintext = cipher.doFinal(bytes, 13, bytes.size - 13)
        try {
            val data = JSONObject(plaintext.toString(Charsets.UTF_8))
            val id = UUID.fromString(data.getString("device"))
            check(file.name == "device-$id" && data.getInt("v") == 1)
            val authority = Base64.getDecoder().decode(data.getString("authority"))
            val ca = CertificateFactory.getInstance("X.509").generateCertificate(ByteArrayInputStream(authority)) as X509Certificate
            val bearer = Base64.getUrlDecoder().decode(data.getString("token"))
            check(bearer.size == 32)
            Device(id, data.getString("host"), data.optString("address"), ca, bearer)
        } finally { plaintext.fill(0) }
    }

    private fun java.io.InputStream.readNBytesCompat(limit: Int): ByteArray {
        val buffer = ByteArray(limit)
        var offset = 0
        while (offset < limit) {
            val read = read(buffer, offset, limit - offset)
            if (read < 0) break
            offset += read
        }
        return buffer.copyOf(offset)
    }

    private fun key(create: Boolean = true): SecretKey {
        val alias = "wolfdeck.pairing.v1"
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(alias, null) as? SecretKey)?.let { return it }
        check(create)
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
            init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build())
        }.generateKey()
    }
}
