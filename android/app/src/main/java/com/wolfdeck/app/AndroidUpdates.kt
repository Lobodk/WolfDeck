package com.wolfdeck.app

import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.os.SystemClock
import androidx.core.content.FileProvider
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import org.json.JSONArray
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.URI
import java.security.MessageDigest
import java.time.Instant
import javax.net.ssl.HttpsURLConnection

internal class AndroidUpdates(private val context: Context) {
    private val cache = File(context.cacheDir, "updates")
    private val state = context.getSharedPreferences("verified-updates", Context.MODE_PRIVATE)
    private val manager get() = context.packageManager
    private val installed: PackageInfo
        get() = manager.getPackageInfo(context.packageName, PackageManager.GET_SIGNING_CERTIFICATES)
    private val packageFile get() = File(cache, ANDROID_ASSET)

    suspend fun check(): VerifiedAndroidUpdate? {
        val current = UpdateVersion.parse(installed.versionName.orEmpty()) ?: throw InvalidUpdate(R.string.updates_version)
        val deadline = SystemClock.elapsedRealtime() + 35_000
        val releases = JSONArray(read(URI("https://api.github.com/repos/$UPDATE_REPOSITORY/releases?per_page=30"),
            2 * 1024 * 1024, deadline).decodeToString())
        val candidates = (0 until releases.length()).mapNotNull { index ->
            val release = releases.getJSONObject(index)
            if (release.getBoolean("draft") || release.getBoolean("prerelease") != (current.channel == "beta")) {
                return@mapNotNull null
            }
            val tag = release.getString("tag_name")
            val version = if (tag.startsWith('v')) UpdateVersion.parse(tag.drop(1)) else null
            if (version == null || version <= current || version.channel != current.channel) return@mapNotNull null
            val assets = release.getJSONArray("assets")
            val names = (0 until assets.length()).map { assets.getJSONObject(it).getString("name") }
            if ("manifest.json" !in names && "manifest.sig" !in names) return@mapNotNull null
            Triple(version, tag, names)
        }
        val (_, tag, names) = candidates.maxByOrNull { it.first } ?: return null
        val hasDelegation = "update-key.json" in names
        requireUpdate(listOf("manifest.json", "manifest.sig", ANDROID_ASSET,
            "WolfDeck-Setup-x64.exe", "WolfDeck-Portable-x64.zip").all { name -> names.count { it == name } == 1 } &&
            names.count { it == "update-key.json" } == names.count { it == "update-key.sig" } &&
            names.count { it == "update-key.json" } <= 1, R.string.updates_inventory)
        val verified = UpdateTrust(context.getString(R.string.android_update_root)).verify(tag,
            read(asset(tag, "manifest.json"), MAX_MANIFEST_BYTES, deadline),
            read(asset(tag, "manifest.sig"), 64, deadline),
            if (hasDelegation) read(asset(tag, "update-key.json"), MAX_DELEGATION_BYTES, deadline) else null,
            if (hasDelegation) read(asset(tag, "update-key.sig"), 64, deadline) else null,
            Instant.now())
        val lastSequence = state.getLong("sequence", 0)
        requireUpdate(verified.epoch >= state.getInt("epoch", 0) && verified.sequence >= lastSequence &&
            (verified.sequence != lastSequence || verified.digest == state.getString("digest", null)),
            R.string.updates_sequence)
        if (!state.edit().putLong("sequence", verified.sequence).putInt("epoch", verified.epoch)
                .putString("digest", verified.digest).commit()) throw IOException()
        return verified
    }

    suspend fun download(update: VerifiedAndroidUpdate, progress: suspend (Int) -> Unit) {
        checkFresh(update)
        if (!cache.isDirectory && !cache.mkdirs()) throw IOException()
        val partial = File.createTempFile("wolfdeck-update-", ".apk", context.cacheDir)
        try {
            val deadline = SystemClock.elapsedRealtime() + 30 * 60_000
            request(asset(update.tag, ANDROID_ASSET), deadline, allowAssetRedirects = true) { response ->
                requireUpdate(response.contentLengthLong < 0 || response.contentLengthLong == update.size, R.string.updates_size)
                val digest = MessageDigest.getInstance("SHA-256")
                partial.outputStream().buffered().use { output ->
                    var previous = -1
                    val bytes = chunks(response.inputStream, update.size, deadline) { buffer, count, total ->
                        digest.update(buffer, 0, count)
                        output.write(buffer, 0, count)
                        val percent = (total * 100 / update.size).toInt()
                        if (percent != previous) {
                            previous = percent
                            progress(percent)
                        }
                    }
                    requireUpdate(bytes == update.size, R.string.updates_size)
                    requireUpdate(MessageDigest.isEqual(digest.digest(), update.sha256), R.string.updates_hash)
                }
            }
            verifyPackage(partial, update, rehash = false)
            if (!partial.renameTo(packageFile)) throw IOException()
        } finally {
            partial.delete()
        }
    }

    suspend fun installer(update: VerifiedAndroidUpdate): Intent {
        verifyPackage(packageFile, update, rehash = true)
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.updates", packageFile)
        return Intent(Intent.ACTION_VIEW).setDataAndType(uri, "application/vnd.android.package-archive")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    }

    private fun checkFresh(update: VerifiedAndroidUpdate) {
        requireUpdate(update.expires > Instant.now(), R.string.updates_dates)
        requireUpdate(update.digest == state.getString("digest", null), R.string.updates_sequence)
    }

    private suspend fun verifyPackage(file: File, update: VerifiedAndroidUpdate, rehash: Boolean) {
        checkFresh(update)
        requireUpdate(file.isFile && file.length() == update.size, R.string.updates_size)
        if (rehash) {
            val digest = MessageDigest.getInstance("SHA-256")
            val size = chunks(file.inputStream(), update.size, SystemClock.elapsedRealtime() + 60_000) {
                buffer, count, _ -> digest.update(buffer, 0, count)
            }
            requireUpdate(size == update.size, R.string.updates_size)
            requireUpdate(MessageDigest.isEqual(digest.digest(), update.sha256), R.string.updates_hash)
        }
        val current = installed
        val downloaded = manager.getPackageArchiveInfo(file.absolutePath, PackageManager.GET_SIGNING_CERTIFICATES)
            ?: throw InvalidUpdate(R.string.updates_apk)
        val signers = current.signingInfo?.apkContentsSigners.orEmpty().map { it.toByteArray().sha256().hex() }.toSet()
        val newSigners = downloaded.signingInfo?.apkContentsSigners.orEmpty().map { it.toByteArray().sha256().hex() }.toSet()
        requireUpdate(downloaded.packageName == context.packageName, R.string.updates_package)
        requireUpdate(downloaded.versionName == update.tag.drop(1), R.string.updates_version)
        requireUpdate(downloaded.longVersionCode > current.longVersionCode, R.string.updates_version_code)
        requireUpdate(signers.isNotEmpty() && signers == newSigners, R.string.updates_certificate)
        requireUpdate(downloaded.applicationInfo?.minSdkVersion?.let { it <= android.os.Build.VERSION.SDK_INT } == true,
            R.string.updates_android_version)
    }

    private fun asset(tag: String, name: String) =
        URI("https://github.com/$UPDATE_REPOSITORY/releases/download/$tag/$name")

    private suspend fun read(uri: URI, max: Int, deadline: Long): ByteArray =
        request(uri, deadline, allowAssetRedirects = uri.host == "github.com") { response ->
            requireUpdate(response.contentLengthLong <= max, R.string.updates_size)
            val body = ByteArrayOutputStream()
            chunks(response.inputStream, max.toLong(), deadline) { bytes, count, _ -> body.write(bytes, 0, count) }
            body.toByteArray()
        }

    private suspend fun <T> request(uri: URI, deadline: Long, allowAssetRedirects: Boolean,
        read: suspend (HttpsURLConnection) -> T): T {
        var target = uri
        repeat(5) { hop ->
            currentCoroutineContext().ensureActive()
            val timeout = (deadline - SystemClock.elapsedRealtime()).coerceAtMost(10_000).toInt()
            if (timeout <= 0) throw IOException()
            requireUpdate(target.scheme == "https" && target.rawUserInfo == null && target.rawFragment == null &&
                target.port in listOf(-1, 443) && (hop == 0 || target.host in
                    setOf("release-assets.githubusercontent.com", "objects.githubusercontent.com")),
                R.string.updates_redirect)
            val response = target.toURL().openConnection() as HttpsURLConnection
            try {
                response.instanceFollowRedirects = false
                response.useCaches = false
                response.connectTimeout = timeout
                response.readTimeout = timeout
                response.setRequestProperty("User-Agent", "WolfDeck-Updater/1")
                response.setRequestProperty("Accept-Encoding", "identity")
                when (response.responseCode) {
                    200 -> return read(response)
                    301, 302, 303, 307, 308 -> {
                        requireUpdate(allowAssetRedirects, R.string.updates_redirect)
                        val location = response.getHeaderField("Location")
                            ?: throw InvalidUpdate(R.string.updates_redirect)
                        target = try { target.resolve(location) } catch (error: IllegalArgumentException) {
                            throw InvalidUpdate(R.string.updates_redirect, error)
                        }
                    }
                    else -> throw IOException()
                }
            } finally {
                response.disconnect()
            }
        }
        throw InvalidUpdate(R.string.updates_redirect)
    }

    private suspend fun chunks(source: InputStream, limit: Long, deadline: Long,
        consume: suspend (ByteArray, Int, Long) -> Unit): Long {
        source.use {
            val buffer = ByteArray(64 * 1024)
            var total = 0L
            while (true) {
                currentCoroutineContext().ensureActive()
                if (SystemClock.elapsedRealtime() >= deadline) throw IOException()
                val count = source.read(buffer)
                if (count < 0) return total
                total += count
                requireUpdate(total <= limit, R.string.updates_size)
                consume(buffer, count, total)
            }
        }
    }
}
