package com.wolfdeck.app

import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.util.MalformedJsonException
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONException
import java.io.IOException
import java.time.DateTimeException
import javax.net.ssl.SSLException

@Composable
internal fun AndroidUpdateSettings() {
    val context = LocalContext.current
    val client = remember(context) { AndroidUpdates(context.applicationContext) }
    val scope = rememberCoroutineScope()
    var offer by remember { mutableStateOf<VerifiedAndroidUpdate?>(null) }
    var ready by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var status by remember { mutableIntStateOf(0) }
    var progress by remember { mutableIntStateOf(-1) }

    fun run(message: Int, action: suspend () -> Unit) {
        if (busy) return
        busy = true
        status = message
        scope.launch {
            try {
                action()
            } catch (error: CancellationException) {
                throw error
            } catch (error: Exception) {
                status = when (error) {
                    is InvalidUpdate, is SSLException, is MalformedJsonException,
                    is JSONException, is IllegalArgumentException, is DateTimeException -> R.string.updates_untrusted
                    is IOException -> R.string.updates_io
                    else -> R.string.updates_failed
                }
            } finally {
                busy = false
                progress = -1
            }
        }
    }

    Text(stringResource(R.string.updates_title), Modifier.padding(top = 20.dp),
        style = MaterialTheme.typography.titleMedium)
    if (status != 0) Text(stringResource(status))
    if (progress >= 0) LinearProgressIndicator(progress = { progress / 100f })
    TextButton(enabled = !busy, onClick = {
        run(R.string.updates_checking) {
            offer = null
            ready = false
            offer = withContext(Dispatchers.IO) { client.check() }
            status = if (offer == null) R.string.updates_current else 0
        }
    }) { Text(stringResource(R.string.updates_check)) }

    offer?.let { update ->
        Text(stringResource(R.string.updates_available, update.tag.drop(1)))
        if (ready) {
            TextButton(enabled = !busy, onClick = {
                run(R.string.updates_verifying) {
                    if (!context.packageManager.canRequestPackageInstalls()) {
                        context.startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                            Uri.parse("package:${context.packageName}")))
                        status = R.string.updates_permission
                    } else {
                        context.startActivity(withContext(Dispatchers.IO) { client.installer(update) })
                        status = 0
                    }
                }
            }) { Text(stringResource(R.string.updates_install)) }
        } else {
            TextButton(enabled = !busy, onClick = {
                run(R.string.updates_downloading) {
                    withContext(Dispatchers.IO) {
                        client.download(update) { percent -> withContext(Dispatchers.Main) { progress = percent } }
                    }
                    ready = true
                    status = 0
                }
            }) { Text(stringResource(R.string.updates_download)) }
        }
    }
}
