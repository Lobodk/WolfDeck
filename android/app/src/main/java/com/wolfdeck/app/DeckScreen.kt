package com.wolfdeck.app

import android.graphics.Color.parseColor
import android.graphics.ImageDecoder
import android.graphics.drawable.AnimatedImageDrawable
import android.media.MediaExtractor
import android.media.MediaFormat
import android.view.MotionEvent
import android.webkit.WebView
import android.widget.ImageView
import android.widget.VideoView
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

@OptIn(ExperimentalFoundationApi::class)
@Composable
internal fun DeckScreen(state: DeckState, status: Int, fps: Int, asset: (String) -> File?,
    press: (DeckTile, Boolean) -> Unit, settings: () -> Unit, devices: () -> Unit) {
    val positions = remember(state.cells) { state.cells.values.associateBy { it.slot } }
    val playing = remember(positions) { positions.entries.sortedBy { it.key }.filter { (_, tile) ->
        tile.art.asset?.substringAfterLast('.') in setOf("gif", "mp4", "webm")
    }.take(2).map { it.key }.toSet() }
    val context = LocalContext.current
    val icons = remember(context.assets) {
        context.assets.open("catalog.txt").bufferedReader().useLines { lines ->
            lines.associate { line -> val parts = line.split('|'); parts[0] to PathParser().parsePathString(parts[4]).toPath() }
        }
    }
    BoxWithConstraints(Modifier.fillMaxSize().background(Color(0xFF081522))) {
        val compact = maxWidth > maxHeight
        Column(Modifier.fillMaxSize().padding(if (compact) 6.dp else 12.dp)) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                androidx.compose.foundation.Image(
                    painter = androidx.compose.ui.res.painterResource(R.drawable.wolfdeck_logo),
                    contentDescription = null, modifier = Modifier.size(if (compact) 26.dp else 38.dp))
                Column(Modifier.weight(1f).padding(start = 8.dp)) {
                    Text(state.profile, maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis,
                        style = if (compact) MaterialTheme.typography.titleSmall else MaterialTheme.typography.titleMedium)
                    if (!compact) Text(state.page, maxLines = 1, color = MaterialTheme.colorScheme.secondary)
                }
                if (compact && status == R.string.lan_connected) {
                    Text(state.page, Modifier.weight(.6f), maxLines = 1, color = MaterialTheme.colorScheme.secondary)
                }
                val devicesText = stringResource(R.string.deck_devices)
                val settingsText = stringResource(R.string.deck_settings)
                TextButton(onClick = devices, modifier = Modifier.semantics { contentDescription = devicesText }) { Text("▣") }
                TextButton(onClick = settings, modifier = Modifier.semantics { contentDescription = settingsText }) { Text("⚙") }
            }
            if (!compact || status != R.string.lan_connected)
                Text(stringResource(status), Modifier.padding(bottom = 4.dp), maxLines = 1, style = MaterialTheme.typography.labelMedium)
            BoxWithConstraints(Modifier.fillMaxWidth().weight(1f), contentAlignment = Alignment.Center) {
                val density = LocalDensity.current
                val gapPixels = minOf(with(density) { state.gap.dp.roundToPx() },
                    constraints.maxWidth / (state.columns * 2), constraints.maxHeight / (state.rows * 2))
                val ratio = if (state.rectangular) 1.65 else 1.0
                val cellPixels = minOf(((constraints.maxWidth - gapPixels * (state.columns - 1)) / (state.columns * ratio)).toInt(),
                    (constraints.maxHeight - gapPixels * (state.rows - 1)) / state.rows).coerceAtLeast(0)
                val gap = with(density) { gapPixels.toDp() }
                val size = with(density) { cellPixels.toDp() }
                if (size > 0.dp) Column(verticalArrangement = Arrangement.spacedBy(gap)) {
                    repeat(state.rows) { row ->
                        Row(horizontalArrangement = Arrangement.spacedBy(gap)) {
                            repeat(state.columns) { column ->
                                val slot = row * state.columns + column
                                val tile = positions[slot]
                                key(tile?.id ?: slot) {
                                    DeckKey(tile, size * ratio.toFloat(), size, tile?.art?.icon?.let(icons::get),
                                        slot in playing, fps, asset, press)
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun DeckKey(tile: DeckTile?, width: androidx.compose.ui.unit.Dp, height: androidx.compose.ui.unit.Dp,
    icon: androidx.compose.ui.graphics.Path?, animate: Boolean, fps: Int,
    asset: (String) -> File?, press: (DeckTile, Boolean) -> Unit) {
    val size = minOf(width, height)
    val shape = RoundedCornerShape(minOf(12.dp, size / 5))
    val modifier = Modifier.size(width, height)
    if (tile == null) {
        Box(modifier.clip(shape).background(Color(0xFF102131)).border(1.dp, Color(0xFF314758), shape))
        return
    }
    val art = tile.art
    val reading = tile.reading
    val stateLabel = when (reading?.active) {
        true -> stringResource(R.string.deck_status_active)
        false -> stringResource(R.string.deck_status_inactive)
        null -> if (reading?.available == false) stringResource(R.string.deck_status_unavailable) else ""
    }
    val tint = when {
        reading?.active == true -> Color(0xFF50DDF0)
        reading?.available == false -> Color(0xFF7791AA)
        else -> color(art.textColor)
    }
    val edge = if (reading?.active == true) tint else Color(0xFF526582).copy(alpha = .65f)
    Box(modifier.clip(shape).background(Brush.linearGradient(listOf(color(art.color), color(art.accent))))
        .border(1.dp, edge, shape)
        .semantics { if (stateLabel.isNotEmpty()) stateDescription = stateLabel }
        .combinedClickable(onClick = { press(tile, false) }, onLongClick = { press(tile, true) })) {
        if (art.asset != null && !art.assetIcon && art.content != "text") TileMedia(art.asset, art, animate, fps, asset)
        val alignment = when (art.textPosition) {
            "top" -> Alignment.TopCenter
            "bottom" -> Alignment.BottomCenter
            else -> Alignment.Center
        }
        val hasIcon = art.content != "text" && (icon != null && art.asset == null || art.assetIcon && art.asset != null)
        val textSize = minOf(art.size.toFloat(), (size.value * .16f).coerceIn(5f, 18f))
        val padding = minOf(5.dp, size / 10)
        Column(Modifier.align(if (reading != null || hasIcon) Alignment.Center else alignment).fillMaxWidth().padding(padding),
            horizontalAlignment = Alignment.CenterHorizontally) {
            if (hasIcon) {
                val iconSize = minOf(64.dp, size * minOf(art.iconSize / 100f, if (reading != null) .36f else .65f))
                val iconTint = art.iconColor?.let(::color) ?: Color(0xFFD9F6FF)
                if (art.assetIcon && art.asset != null) Box(Modifier.size(iconSize)) {
                    TileMedia(art.asset, art, false, fps, asset)
                } else if (icon != null) Canvas(Modifier.size(iconSize)) {
                    scale(this.size.width / 24f, this.size.height / 24f, androidx.compose.ui.geometry.Offset.Zero) {
                        drawPath(icon, iconTint, style = Stroke(width = 1.65f, cap = StrokeCap.Round, join = StrokeJoin.Round))
                    }
                }
            }
            if (art.content != "icon")
                DeckLabel(tile.label, art, textSize, size.value * if (reading == null) .36f else .26f)
            if (reading != null) {
                val value = reading.value?.let {
                    val number = java.text.NumberFormat.getNumberInstance().apply { maximumFractionDigits = 1 }.format(it)
                    if (reading.unit == "%") "$number%" else "$number ${reading.unit}".trimEnd()
                } ?: when (reading.active) { true -> "●"; false -> "○"; null -> "—" }
                Text(value, color = tint, maxLines = 1, fontSize = (textSize * 1.1f).sp, lineHeight = (textSize * 1.2f).sp)
            }
        }
        if (reading?.value != null && reading.unit == "%") {
            LinearProgressIndicator(progress = { (reading.value.toFloat() / 100).coerceIn(0f, 1f) },
                modifier = Modifier.align(Alignment.BottomCenter).padding(horizontal = padding, vertical = 2.dp)
                    .fillMaxWidth().height(2.dp), color = tint)
        }
    }
}

@Composable
private fun DeckLabel(label: String, art: TileArt, maximum: Float, height: Float) {
    val measure = rememberTextMeasurer()
    val density = LocalDensity.current
    val family = when (art.font) { "serif" -> FontFamily.Serif; "monospace" -> FontFamily.Monospace; else -> FontFamily.SansSerif }
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val widthPx = constraints.maxWidth
        val heightPx = with(density) { height.dp.toPx() }
        val result = remember(label, widthPx, heightPx, maximum, family, density) {
            var fallback = "" to 5
            for (size in maximum.toInt().coerceAtLeast(5) downTo 5) {
                val style = TextStyle(fontFamily = family, fontSize = size.sp)
                val lines = (heightPx / with(density) { (size * 1.16f).sp.toPx() }).toInt().coerceIn(1, 2)
                fun fits(text: String) = measure.measure(text, style = style, softWrap = false, maxLines = 1).size.width <= widthPx
                val formatted = wrapLabel(label, lines, size == 5, ::fits)
                if (formatted != null) { fallback = formatted to size; break }
            }
            fallback
        }
        Text(result.first, Modifier.fillMaxWidth(), color = color(art.textColor), fontFamily = family,
            fontSize = result.second.sp, lineHeight = (result.second * 1.16f).sp, maxLines = 2,
            softWrap = false, textAlign = TextAlign.Center)
    }
}

private fun wrapLabel(value: String, limit: Int, trim: Boolean, fits: (String) -> Boolean): String? {
    val lines = mutableListOf<String>()
    var current = ""
    for (word in value.split(Regex("\\s+")).filter(String::isNotEmpty)) {
        val candidate = if (current.isEmpty()) word else "$current $word"
        if (fits(candidate)) current = candidate
        else if (current.isNotEmpty() && lines.size + 1 < limit && fits(word)) {
            lines.add(current)
            current = word
        } else {
            if (!trim) return null
            while (current.isNotEmpty() && !fits("$current…")) current = current.substringBeforeLast(' ', "")
            lines.add(if (fits("…")) "$current…" else "")
            return lines.joinToString("\n")
        }
    }
    if (current.isNotEmpty()) lines.add(current)
    return lines.joinToString("\n")
}

private fun color(text: String): Color = try { Color(parseColor(text)) } catch (_: IllegalArgumentException) { Color.White }

@Composable
private fun TileMedia(id: String, art: TileArt, animate: Boolean, fps: Int, load: (String) -> File?) {
    val file by produceState<File?>(null, id) { value = withContext(Dispatchers.IO) { load(id) } }
    val path = file ?: return
    val scaled = Modifier.fillMaxSize().graphicsLayer {
        scaleX = art.scale / 100f
        scaleY = art.scale / 100f
        translationX = size.width * art.x / 200f
        translationY = size.height * art.y / 200f
    }
    when (id.substringAfterLast('.')) {
        "mp4", "webm" -> if (animate) {
            val allowed by produceState(false, path, fps) {
                value = withContext(Dispatchers.IO) { videoAllowed(path, fps) }
            }
            if (allowed) AndroidView(factory = { context ->
                object : VideoView(context) {
                    override fun dispatchTouchEvent(event: MotionEvent): Boolean = false
                }.apply {
                    setVideoPath(path.absolutePath)
                    setOnPreparedListener { player ->
                        player.isLooping = true
                        player.setVolume(0f, 0f)
                        start()
                    }
                }
            }, modifier = scaled, onRelease = { it.stopPlayback() }, update = {})
        }
        "svg" -> {
            val data by produceState<String?>(null, path) {
                value = withContext(Dispatchers.IO) {
                    if (path.length() <= 256 * 1024) android.util.Base64.encodeToString(path.readBytes(), android.util.Base64.NO_WRAP)
                    else null
                }
            }
            val encoded = data
            if (encoded != null) AndroidView(factory = { context ->
                object : WebView(context) {
                    override fun dispatchTouchEvent(event: MotionEvent): Boolean = false
                }.apply {
                    setBackgroundColor(android.graphics.Color.TRANSPARENT)
                    settings.javaScriptEnabled = false
                    settings.blockNetworkLoads = true
                    settings.allowFileAccess = false
                    settings.allowContentAccess = false
                    loadData(encoded, "image/svg+xml", "base64")
                }
            }, modifier = scaled, onRelease = { it.destroy() }, update = {})
        }
        else -> {
            val drawable by produceState<android.graphics.drawable.Drawable?>(null, path) {
                value = withContext(Dispatchers.IO) {
                    try {
                        ImageDecoder.decodeDrawable(ImageDecoder.createSource(path)) { decoder, info, _ ->
                            val width = info.size.width
                            val height = info.size.height
                            require(width in 1..4096 && height in 1..4096 && width.toLong() * height <= 16_000_000)
                            val sample = ((maxOf(width, height) + 511) / 512).coerceAtLeast(1)
                            decoder.setTargetSampleSize(sample)
                        }
                    } catch (_: Exception) { null }
                }
            }
            AndroidView(factory = { ImageView(it) }, modifier = scaled, onRelease = { view ->
                (view.drawable as? AnimatedImageDrawable)?.stop()
                view.setImageDrawable(null)
            }, update = { view ->
                view.scaleType = if (art.fit == "crop") ImageView.ScaleType.CENTER_CROP else ImageView.ScaleType.FIT_CENTER
                if (view.drawable !== drawable) view.setImageDrawable(drawable)
                (drawable as? AnimatedImageDrawable)?.let {
                    if (animate) {
                        it.repeatCount = AnimatedImageDrawable.REPEAT_INFINITE
                        it.start()
                    } else it.stop()
                }
            })
        }
    }
}

internal fun videoAllowed(file: File, cap: Int): Boolean {
    val extractor = MediaExtractor()
    try {
        extractor.setDataSource(file.absolutePath)
        for (i in 0 until extractor.trackCount) {
            val track = extractor.getTrackFormat(i)
            val mime = track.getString(MediaFormat.KEY_MIME) ?: continue
            if (!mime.startsWith("video/")) continue
            val fps = if (track.containsKey(MediaFormat.KEY_FRAME_RATE)) track.getInteger(MediaFormat.KEY_FRAME_RATE) else 30
            val width = track.getInteger(MediaFormat.KEY_WIDTH)
            val height = track.getInteger(MediaFormat.KEY_HEIGHT)
            return width in 1..1920 && height in 1..1920 && fps in 1..cap
        }
        return false
    } catch (_: Exception) { return false }
    finally { extractor.release() }
}
