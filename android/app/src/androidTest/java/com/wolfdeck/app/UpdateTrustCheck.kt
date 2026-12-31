package com.wolfdeck.app

import android.app.Activity
import android.app.Instrumentation
import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalConfiguration
import org.bouncycastle.crypto.params.Ed25519PrivateKeyParameters
import org.bouncycastle.crypto.signers.Ed25519Signer
import org.bouncycastle.crypto.util.SubjectPublicKeyInfoFactory
import java.security.SecureRandom
import java.time.Instant
import java.util.Base64

class UpdateTrustCheck : Instrumentation() {
    private var pairingFixture = false
    private var cabinFixture = false

    override fun onCreate(arguments: Bundle?) {
        super.onCreate(arguments)
        pairingFixture = arguments?.getString("pairingFixture") == "true"
        cabinFixture = arguments?.getString("cabinFixture") == "true"
        start()
    }

    override fun onStart() {
        val report = Bundle()
        try {
            if (cabinFixture) {
                showCabin()
                report.putString("stream", "\nPASS: cockpit fixture\n")
            } else if (pairingFixture) {
                pairFixture()
                report.putString("stream", "\nPASS: fixture QR, TLS, manual confirmation and Android Keystore\n")
            } else {
                runChecks()
                report.putString("stream", "\nPASS: Ed25519 root, delegation, invalid signature, invalid key, " +
                    "expired manifest/delegation, duplicate keys, asset inventory, version order\n")
            }
            finish(Activity.RESULT_OK, report)
        } catch (error: Throwable) {
            report.putString("stream", "\nFAIL: ${error.stackTraceToString()}")
            finish(Activity.RESULT_CANCELED, report)
        }
    }

    private fun showCabin() {
        val source = java.io.File(targetContext.filesDir, "cockpit.json")
        val state = DeckState.read(org.json.JSONObject(source.readText()), null)
        check(state.isCabin && state.cells.size == 19 && state.cells.values.none { it.authorized })
        val activity = startActivitySync(android.content.Intent(targetContext, MainActivity::class.java)
            .addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK)) as MainActivity
        waitForIdleSync()
        runOnMainSync {
            activity.requestedOrientation = android.content.pm.ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
            androidx.core.view.WindowCompat.setDecorFitsSystemWindows(activity.window, false)
            androidx.core.view.WindowCompat.getInsetsController(activity.window, activity.window.decorView)
                .hide(androidx.core.view.WindowInsetsCompat.Type.systemBars())
            activity.setContent {
                androidx.compose.runtime.LaunchedEffect(LocalConfiguration.current) {
                    androidx.core.view.WindowCompat.getInsetsController(activity.window, activity.window.decorView)
                        .hide(androidx.core.view.WindowInsetsCompat.Type.systemBars())
                }
                val config = android.content.res.Configuration(LocalConfiguration.current)
                config.setLocale(java.util.Locale.forLanguageTag("es-ES"))
                CompositionLocalProvider(LocalContext provides activity.createConfigurationContext(config),
                    LocalConfiguration provides config) {
                    MaterialTheme(colorScheme = WolfDeckColors) {
                        DeckScreen(state, R.string.lan_connected, 24, { null }, { _, _ -> error("Unauthorized") }, {}, {}, {})
                    }
                }
            }
        }
        waitForIdleSync()
        // The host changes the emulator dimensions while the same composition is mounted.
        repeat(300) {
            if (!source.exists()) return
            Thread.sleep(500)
        }
        error("Cockpit fixture timed out")
    }

    private fun pairFixture() {
        val context = targetContext
        val fixture = java.io.File(context.filesDir, "pairing-fixture.png")
        val bitmap = try { checkNotNull(android.graphics.BitmapFactory.decodeFile(fixture.path)) }
            finally { fixture.delete() }
        val payload = try {
            val pixels = IntArray(bitmap.width * bitmap.height)
            bitmap.getPixels(pixels, 0, bitmap.width, 0, 0, bitmap.width, bitmap.height)
            com.wolfdeck.transport.PairingInvitation.decodeImage(bitmap.width, bitmap.height, pixels)
        } finally { bitmap.recycle() }
        val invitation = readInvitation(payload)
        check(invitation.address == "10.0.2.2")
        val credentials = PairingCredentials(context)
        val result = PairingFlow(credentials, PrivateLan(context)) { code -> check(code.length == 6) }.run(invitation)
        check(result.status == "approved")
        val device = checkNotNull(credentials.load(checkNotNull(result.device)))
        device.bearer.fill(0)
        check(context.getSharedPreferences("deck-display", 0).edit().putBoolean("reconnect", true).commit())
    }

    private fun runChecks() {
        val stable = checkNotNull(UpdateVersion.parse("0.11.3"))
        val hotfix = checkNotNull(UpdateVersion.parse("0.11.3A"))
        check(stable < hotfix && hotfix == UpdateVersion.parse("0.11.3a"))
        check(hotfix < checkNotNull(UpdateVersion.parse("0.11.3B")))
        check(hotfix < checkNotNull(UpdateVersion.parse("0.11.3.1")))
        check(UpdateVersion.parse("0.11.3AA") == null)
        val random = SecureRandom()
        val root = Ed25519PrivateKeyParameters(random)
        val child = Ed25519PrivateKeyParameters(random)
        val trust = UpdateTrust(publicKey(root))
        val now = Instant.parse("2026-12-27T18:00:00Z")
        val manifest = """
            {"schema":1,"repository":"Lobodk/WolfDeck","version":"0.10.1","channel":"stable",
            "sequence":3,"keyEpoch":0,"issuedAt":"2026-12-27T00:00:00Z","expiresAt":"2027-01-27T00:00:00Z",
            "notes":"","assets":[
                {"name":"WolfDeck-Android.apk","platform":"android","size":1000,"sha256":"${"a".repeat(64)}"},
                {"name":"WolfDeck-Portable-x64.zip","platform":"win-x64","size":2000,"sha256":"${"b".repeat(64)}"},
                {"name":"WolfDeck-Setup-x64.exe","platform":"win-x64","size":3000,"sha256":"${"c".repeat(64)}"}]}
        """.trimIndent()
        val delegation = """
            {"schema":1,"repository":"Lobodk/WolfDeck","epoch":1,"publicKey":"${publicKey(child)}",
            "notBefore":"2026-12-27T00:00:00Z","notAfter":"2027-01-20T00:00:00Z"}
        """.trimIndent().encodeToByteArray()
        val payload = manifest.encodeToByteArray()
        val signature = sign(root, payload)
        val tag = "v0.10.1"
        val verified = trust.verify(tag, payload, signature, null, null, now)
        check(verified.size == 1000L && verified.sequence == 3L && verified.sha256.hex() == "a".repeat(64))
        val delegatedPayload = manifest.replace("\"keyEpoch\":0", "\"keyEpoch\":1").encodeToByteArray()
        val delegationSignature = sign(root, delegation)
        val delegatedSignature = sign(child, delegatedPayload)
        check(trust.verify(tag, delegatedPayload, delegatedSignature, delegation, delegationSignature, now).epoch == 1)

        rejected { trust.verify(tag, payload + byteArrayOf(32), signature, null, null, now) }
        rejected { trust.verify(tag, payload, sign(child, payload), null, null, now) }
        rejected { trust.verify("v0.10.2", payload, signature, null, null, now) }
        rejected { trust.verify(tag, payload, signature, null, null, Instant.parse("2027-01-28T00:00:00Z")) }
        rejected { trust.verify(tag, delegatedPayload, delegatedSignature, delegation, null, now) }
        rejected {
            trust.verify(tag, delegatedPayload, delegatedSignature, delegation, delegationSignature,
                Instant.parse("2027-01-21T00:00:00Z"))
        }
        for (invalid in listOf(
            manifest.replace("\"schema\":1", "\"schema\":1,\"schema\":1"),
            manifest.replace("WolfDeck-Setup-x64.exe", "unknown.exe"),
            manifest.replace("\"size\":1000", "\"size\":536870913"),
            manifest.replace("\"channel\":\"stable\"", "\"channel\":\"beta\"")
        )) {
            val input = invalid.encodeToByteArray()
            rejected { trust.verify(tag, input, sign(root, input), null, null, now) }
        }
        check(UpdateVersion.parse("0.10.0")!! > UpdateVersion.parse("0.10.0-beta.2")!!)
        check(UpdateVersion.parse("0.10.0-preview") == null)
    }

    private fun rejected(action: () -> Unit) {
        try {
            action()
        } catch (_: InvalidUpdate) {
            return
        }
        error("Untrusted update was accepted")
    }

    private fun publicKey(key: Ed25519PrivateKeyParameters) = Base64.getEncoder().encodeToString(
        SubjectPublicKeyInfoFactory.createSubjectPublicKeyInfo(key.generatePublicKey()).encoded)

    private fun sign(key: Ed25519PrivateKeyParameters, data: ByteArray): ByteArray =
        Ed25519Signer().apply {
            init(true, key)
            update(data, 0, data.size)
        }.generateSignature()
}
