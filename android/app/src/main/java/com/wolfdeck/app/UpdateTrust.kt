package com.wolfdeck.app

import android.util.JsonReader
import android.util.JsonToken
import org.bouncycastle.crypto.params.Ed25519PublicKeyParameters
import org.bouncycastle.crypto.signers.Ed25519Signer
import org.bouncycastle.crypto.util.PublicKeyFactory
import org.json.JSONObject
import java.io.IOException
import java.security.MessageDigest
import java.time.Duration
import java.time.Instant
import java.time.OffsetDateTime
import java.time.DateTimeException
import java.util.Base64

internal const val ANDROID_ASSET = "WolfDeck-Android.apk"
internal const val UPDATE_REPOSITORY = "Lobodk/WolfDeck"
internal const val MAX_UPDATE_BYTES = 512L * 1024 * 1024
internal const val MAX_MANIFEST_BYTES = 64 * 1024
internal const val MAX_DELEGATION_BYTES = 4096

internal class InvalidUpdate(val reason: Int = R.string.updates_manifest_invalid, cause: Throwable? = null) : IOException(cause)

internal fun requireUpdate(condition: Boolean, reason: Int = R.string.updates_manifest_invalid) {
    if (!condition) throw InvalidUpdate(reason)
}

internal data class UpdateVersion(val major: Int, val minor: Int, val patch: Int, val beta: Int?,
    val revision: Int = 0, val hotfix: Char = '\u0000') :
    Comparable<UpdateVersion> {
    val channel get() = if (beta == null) "stable" else "beta"

    override fun compareTo(other: UpdateVersion) =
        compareValuesBy(this, other, { it.major }, { it.minor }, { it.patch }, { it.revision },
            { it.hotfix }, { it.beta ?: Int.MAX_VALUE })

    companion object {
        private val format = Regex("""(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:\.([1-9][0-9]{0,8}))?([A-Za-z])?(?:-beta(?:\.([1-9][0-9]{0,8}))?)?""")

        fun parse(value: String): UpdateVersion? {
            val match = format.matchEntire(value) ?: return null
            val (major, minor, patch, revision, hotfix, beta) = match.destructured
            return UpdateVersion(major.toInt(), minor.toInt(), patch.toInt(),
                if ("-beta" in value) beta.toIntOrNull() ?: 0 else null,
                revision.toIntOrNull() ?: 0, hotfix.singleOrNull()?.uppercaseChar() ?: '\u0000')
        }
    }
}

internal data class VerifiedAndroidUpdate(
    val tag: String, val size: Long, val sha256: ByteArray, val sequence: Long,
    val epoch: Int, val digest: String, val expires: Instant
)

internal fun ByteArray.sha256() = MessageDigest.getInstance("SHA-256").digest(this)
internal fun ByteArray.hex() = joinToString("") { "%02x".format(it) }

internal class UpdateTrust(private val root: String) {
    fun verify(tag: String, manifest: ByteArray, signature: ByteArray, delegation: ByteArray?,
        delegationSignature: ByteArray?, now: Instant): VerifiedAndroidUpdate {
        var signingKey = readKey(root)
        var epoch = 0
        var delegatedUntil = Instant.MAX
        if (delegation != null || delegationSignature != null) {
            if (delegation == null || delegationSignature == null) throw InvalidUpdate(R.string.updates_delegation)
            verifySignature(signingKey, delegation, delegationSignature, MAX_DELEGATION_BYTES, R.string.updates_delegation)
            val key = decode(delegation, "schema", "repository", "epoch", "publicKey", "notBefore", "notAfter")
            val start = timestamp(key.text("notBefore"))
            delegatedUntil = timestamp(key.text("notAfter"))
            val number = key.integer("epoch")
            requireUpdate(key.integer("schema") == 1L && key.text("repository") == UPDATE_REPOSITORY &&
                number in 1..Int.MAX_VALUE.toLong(), R.string.updates_delegation)
            requireUpdate(start <= now && delegatedUntil > now &&
                Duration.between(start, delegatedUntil) <= Duration.ofDays(366), R.string.updates_dates)
            epoch = number.toInt()
            signingKey = readKey(key.text("publicKey"))
        }

        verifySignature(signingKey, manifest, signature, MAX_MANIFEST_BYTES, R.string.updates_signature)
        val value = decode(manifest, "schema", "repository", "version", "channel", "sequence",
            "keyEpoch", "issuedAt", "expiresAt", "notes", "assets")
        val version = value.text("version")
        val parsed = UpdateVersion.parse(version) ?: throw InvalidUpdate()
        val issued = timestamp(value.text("issuedAt"))
        val expiry = timestamp(value.text("expiresAt"))
        val sequence = value.integer("sequence")
        requireUpdate(tag == "v$version" && value.integer("schema") == 1L &&
            value.text("repository") == UPDATE_REPOSITORY && value.text("channel") == parsed.channel &&
            value.integer("keyEpoch") == epoch.toLong() && sequence >= 1 && value.text("notes").length <= 12_000)
        requireUpdate(issued <= now.plusSeconds(300) && expiry > now && expiry > issued &&
            Duration.between(issued, expiry) <= Duration.ofDays(180), R.string.updates_dates)

        val assets = value.getJSONArray("assets")
        val platforms = mutableMapOf(ANDROID_ASSET to "android", "WolfDeck-Setup-x64.exe" to "win-x64",
            "WolfDeck-Portable-x64.zip" to "win-x64")
        requireUpdate(assets.length() == platforms.size)
        var android: VerifiedAndroidUpdate? = null
        repeat(assets.length()) { index ->
            val asset = assets.getJSONObject(index)
            asset.requireKeys("name", "platform", "size", "sha256")
            val name = asset.text("name")
            val size = asset.integer("size")
            val hash = asset.text("sha256")
            requireUpdate(platforms.remove(name) == asset.text("platform") && size in 1..MAX_UPDATE_BYTES &&
                hash.matches(Regex("[0-9a-fA-F]{64}")))
            if (name == ANDROID_ASSET) {
                android = VerifiedAndroidUpdate(tag, size, hash.chunked(2).map { it.toInt(16).toByte() }.toByteArray(),
                    sequence, epoch, manifest.sha256().hex(), minOf(expiry, delegatedUntil))
            }
        }
        return android ?: throw InvalidUpdate()
    }

    // Android 10 and 11's Instant.parse rejects an explicit UTC offset.
    private fun timestamp(value: String): Instant = try {
        OffsetDateTime.parse(value).toInstant()
    } catch (error: DateTimeException) {
        throw InvalidUpdate(R.string.updates_dates, error)
    }

    private fun readKey(encoded: String): Ed25519PublicKeyParameters {
        requireUpdate(encoded.length in 1..90, R.string.updates_key)
        try {
            return PublicKeyFactory.createKey(Base64.getDecoder().decode(encoded))
                as? Ed25519PublicKeyParameters ?: throw InvalidUpdate(R.string.updates_key)
        } catch (error: IllegalArgumentException) {
            throw InvalidUpdate(R.string.updates_key, error)
        } catch (error: IOException) {
            throw InvalidUpdate(R.string.updates_key, error)
        }
    }

    private fun verifySignature(key: Ed25519PublicKeyParameters, data: ByteArray, signature: ByteArray, max: Int, reason: Int) {
        requireUpdate(data.size in 1..max && signature.size == 64, reason)
        val verifier = Ed25519Signer()
        verifier.init(false, key)
        verifier.update(data, 0, data.size)
        requireUpdate(verifier.verifySignature(signature), reason)
    }

    private fun decode(bytes: ByteArray, vararg fields: String): JSONObject {
        val json = Charsets.UTF_8.newDecoder().decode(java.nio.ByteBuffer.wrap(bytes)).toString()
        JsonReader(json.reader()).use {
            checkStructure(it, 0)
            requireUpdate(it.peek() == JsonToken.END_DOCUMENT)
        }
        return JSONObject(json).apply { requireKeys(*fields) }
    }

    private fun checkStructure(reader: JsonReader, depth: Int) {
        requireUpdate(depth <= 8)
        when (reader.peek()) {
            JsonToken.BEGIN_OBJECT -> {
                val names = mutableSetOf<String>()
                reader.beginObject()
                while (reader.hasNext()) {
                    requireUpdate(names.add(reader.nextName()))
                    checkStructure(reader, depth + 1)
                }
                reader.endObject()
            }
            JsonToken.BEGIN_ARRAY -> {
                reader.beginArray()
                while (reader.hasNext()) checkStructure(reader, depth + 1)
                reader.endArray()
            }
            else -> reader.skipValue()
        }
    }

    private fun JSONObject.requireKeys(vararg allowed: String) =
        requireUpdate(keys().asSequence().toSet() == allowed.toSet())

    private fun JSONObject.text(name: String) = get(name) as? String ?: throw InvalidUpdate()

    private fun JSONObject.integer(name: String): Long = when (val value = get(name)) {
        is Int -> value.toLong()
        is Long -> value
        else -> throw InvalidUpdate()
    }
}
