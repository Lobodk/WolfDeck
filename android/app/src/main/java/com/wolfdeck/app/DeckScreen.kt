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
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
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
import androidx.compose.ui.input.pointer.pointerInput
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
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Constraints
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID

internal data class DeckIconShape(val outline: androidx.compose.ui.graphics.Path,
    val fill: androidx.compose.ui.graphics.Path?, val viewport: Float, val strokeWidth: Float)

@Composable
internal fun Modifier.momentaryKey(tile: DeckTile, hold: (DeckTile, UUID, Boolean) -> Unit,
    highlight: (Boolean) -> Unit = {}): Modifier {
    val send by rememberUpdatedState(hold)
    val visual by rememberUpdatedState(highlight)
    return pointerInput(tile.id) {
        detectTapGestures(onPress = {
            val touch = UUID.randomUUID()
            visual(true)
            send(tile, touch, true)
            try { tryAwaitRelease() }
            finally {
                send(tile, touch, false)
                visual(false)
            }
        })
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
internal fun DeckScreen(state: DeckState, status: Int, fps: Int, asset: (String) -> File?,
    press: (DeckTile, Boolean) -> Unit, navigate: (Boolean) -> Unit, settings: () -> Unit, devices: () -> Unit,
    hold: (DeckTile, UUID, Boolean) -> Unit = { _, _, _ -> },
    select: (String, String) -> Unit = { _, _ -> }) {
    val positions = remember(state.cells) { state.cells.values.associateBy { it.slot } }
    val playing = remember(positions) { positions.entries.sortedBy { it.key }.filter { (_, tile) ->
        tile.art.asset?.substringAfterLast('.') in setOf("gif", "mp4", "webm")
    }.take(2).map { it.key }.toSet() }
    val context = LocalContext.current
    val icons = remember(context.assets) {
        context.assets.open("catalog.txt").bufferedReader().useLines { lines ->
            lines.associate { line ->
                val parts = line.split('|')
                parts[0] to DeckIconShape(PathParser().parsePathString(parts[4]).toPath(),
                    parts.getOrNull(7)?.takeIf { it.isNotEmpty() }?.let { PathParser().parsePathString(it).toPath() },
                    parts.getOrNull(5)?.toFloat() ?: 24f, parts.getOrNull(6)?.toFloat() ?: 1.65f)
            }
        }
    }
    if (state.isCabin) {
        CabinScreen(state, icons, fps, asset, press, navigate, settings, devices, status, hold, select)
        return
    }
    val occupied = remember(positions) { positions.toSortedMap().values.toList() }
    BoxWithConstraints(Modifier.fillMaxSize().background(Color(0xFF080F1A))) {
        val compact = maxWidth > maxHeight
        val inlineSelectors = maxWidth >= 540.dp
        Column(Modifier.fillMaxSize().padding(horizontal = 6.dp, vertical = 3.dp)) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                androidx.compose.foundation.Image(
                    painter = androidx.compose.ui.res.painterResource(R.drawable.wolfdeck_logo),
                    contentDescription = null, modifier = Modifier.size(24.dp))
                Row(Modifier.weight(1f).padding(start = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f, fill = false)) {
                        Text(state.profile, maxLines = 1, overflow = TextOverflow.Ellipsis,
                            style = MaterialTheme.typography.titleSmall)
                        if (!compact) Text(state.page, maxLines = 1, style = MaterialTheme.typography.labelSmall,
                            color = MaterialTheme.colorScheme.secondary)
                    }
                    if (inlineSelectors && state.profiles.isNotEmpty()) {
                        Spacer(Modifier.width(8.dp))
                        DeckSelectors(state, select)
                    }
                }
                if (compact && status == R.string.lan_connected) {
                    Text(state.page, Modifier.weight(.6f), maxLines = 1, style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.secondary)
                }
                val devicesText = stringResource(R.string.deck_devices)
                val settingsText = stringResource(R.string.deck_settings)
                if (state.previousPage || state.nextPage) {
                    val previous = stringResource(R.string.deck_previous_page)
                    val next = stringResource(R.string.deck_next_page)
                    IconButton(onClick = { navigate(true) }, enabled = state.previousPage,
                        modifier = Modifier.semantics { contentDescription = previous }) { Text("‹") }
                    IconButton(onClick = { navigate(false) }, enabled = state.nextPage,
                        modifier = Modifier.semantics { contentDescription = next }) { Text("›") }
                }
                IconButton(onClick = devices, modifier = Modifier.semantics { contentDescription = devicesText }) { Text("▣") }
                IconButton(onClick = settings, modifier = Modifier.semantics { contentDescription = settingsText }) { Text("⚙") }
            }
            if (!inlineSelectors) DeckSelectors(state, select)
            if (status != R.string.lan_connected)
                Text(stringResource(status), Modifier.padding(bottom = 4.dp), maxLines = 1, style = MaterialTheme.typography.labelMedium)
            BoxWithConstraints(Modifier.fillMaxWidth().weight(1f), contentAlignment = Alignment.Center) {
                val density = LocalDensity.current
                if (state.automatic) {
                    if (occupied.isEmpty()) Text(stringResource(R.string.deck_empty_page))
                    else {
                        val width = constraints.maxWidth
                        val height = constraints.maxHeight
                        val count = occupied.size
                        val gapPixels = minOf(with(density) { state.gap.dp.roundToPx() }, minOf(width, height) / count / 2)
                        val rows = automaticRows(count, width, height, gapPixels, state.rectangular)
                        val gap = with(density) { gapPixels.toDp() }
                        Column(verticalArrangement = Arrangement.spacedBy(gap)) {
                            var start = 0
                            repeat(rows) { row ->
                                val columns = count / rows + if (row < count % rows) 1 else 0
                                val usableWidth = width - gapPixels * (columns - 1)
                                val usableHeight = height - gapPixels * (rows - 1)
                                val rowHeight = usableHeight * (row + 1) / rows - usableHeight * row / rows
                                Row(horizontalArrangement = Arrangement.spacedBy(gap)) {
                                    repeat(columns) { column ->
                                        val tile = occupied[start + column]
                                        val keyWidth = usableWidth * (column + 1) / columns - usableWidth * column / columns
                                        key(tile.id) {
                                            DeckKey(tile, with(density) { keyWidth.toDp() }, with(density) { rowHeight.toDp() },
                                                tile.art.icon?.let(icons::get), tile.slot in playing, fps, asset, press, hold)
                                        }
                                    }
                                }
                                start += columns
                            }
                        }
                    }
                    return@BoxWithConstraints
                }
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
                                        slot in playing, fps, asset, press, hold)
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

internal fun automaticRows(count: Int, width: Int, height: Int, gap: Int, rectangular: Boolean): Int =
    (1..count).maxByOrNull { rows ->
        val columns = (count + rows - 1) / rows
        val w = (width - (columns - 1) * gap).toDouble() / columns
        val h = (height - (rows - 1) * gap).toDouble() / rows
        minOf(w / if (rectangular) 1.65 else 1.0, h)
    } ?: 1

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun DeckKey(tile: DeckTile?, width: androidx.compose.ui.unit.Dp, height: androidx.compose.ui.unit.Dp,
    icon: DeckIconShape?, animate: Boolean, fps: Int,
    asset: (String) -> File?, press: (DeckTile, Boolean) -> Unit, hold: (DeckTile, UUID, Boolean) -> Unit) {
    val size = minOf(width, height)
    val shape = RoundedCornerShape(minOf(12.dp, size / 5))
    val modifier = Modifier.size(width, height)
    if (tile == null) {
        Box(modifier.clip(shape).background(Color(0xFF14283C)).border(1.dp, Color(0xFF25455C), shape))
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
        reading?.available == false -> Color(0xFF7791AA)
        reading?.active == true -> art.statusColor?.let(::color) ?: Color(0xFF54E5A0)
        reading?.active == false -> art.statusColor?.let(::color) ?: Color(0xFFFF7282)
        else -> color(art.textColor)
    }
    val hasStatus = reading?.available == true && reading.active != null
    val edge = if (hasStatus) tint.copy(alpha = .37f) else Color(0xFF25455C)
    val interaction = remember { MutableInteractionSource() }
    val pulsePressed by interaction.collectIsPressedAsState()
    var held by remember { mutableStateOf(false) }
    val pressed = if (tile.momentary) held else pulsePressed
    val wash by animateFloatAsState(if (pressed) .18f else 0f, tween(if (pressed) 55 else 145), label = "press")
    val gesture = if (tile.momentary) Modifier.momentaryKey(tile, hold) { held = it }
        else Modifier.combinedClickable(interactionSource = interaction, indication = null,
            onClick = { press(tile, false) }, onLongClick = { press(tile, true) })
    Box(modifier.clip(shape).background(Brush.linearGradient(listOf(color(art.color), color(art.accent))))
        .border(1.dp, edge, shape)
        .semantics { if (stateLabel.isNotEmpty()) stateDescription = stateLabel }
        .then(gesture)) {
        if (art.asset != null && !art.assetIcon && art.content != "text") TileMedia(art.asset, art, animate, fps, asset)
        if (hasStatus) Box(Modifier.matchParentSize().background(tint.copy(alpha = .09f)))
        if (wash > 0f) Box(Modifier.matchParentSize().background(Color(0xFF9CDFFF).copy(alpha = wash)))
        val alignment = when (art.textPosition) {
            "top" -> Alignment.TopCenter
            "bottom" -> Alignment.BottomCenter
            else -> Alignment.Center
        }
        val hasIcon = art.content != "text" && (icon != null && art.asset == null || art.assetIcon && art.asset != null)
        val textSize = minOf(art.size.toFloat(), (size.value * .15f).coerceIn(5f, 16f))
        val padding = minOf(5.dp, size / 10)
        Column(Modifier.align(if (reading != null || hasIcon) Alignment.Center else alignment).fillMaxWidth().padding(padding),
            horizontalAlignment = Alignment.CenterHorizontally) {
            if (hasIcon) {
                val iconSize = minOf(64.dp, size * minOf(art.iconSize / 100f, if (reading != null) .36f else .65f))
                val iconTint = if (hasStatus) tint else art.iconColor?.let(::color) ?: Color(0xFF62CBFF)
                if (art.assetIcon && art.asset != null) Box(Modifier.size(iconSize)) {
                    TileMedia(art.asset, art, false, fps, asset)
                } else if (icon != null) Canvas(Modifier.size(iconSize)) {
                    scale(this.size.width / icon.viewport, this.size.height / icon.viewport, androidx.compose.ui.geometry.Offset.Zero) {
                        drawPath(icon.outline, iconTint, style = Stroke(width = icon.strokeWidth, cap = StrokeCap.Round, join = StrokeJoin.Round))
                        icon.fill?.let { drawPath(it, iconTint) }
                    }
                }
            }
            if (reading != null) {
                val value = reading.value?.let {
                    val number = java.text.NumberFormat.getNumberInstance().apply { maximumFractionDigits = 1 }.format(it)
                    if (reading.unit == "%") "$number%" else "$number ${reading.unit}".trimEnd()
                } ?: when (reading.active) { true -> "✓"; false -> "×"; null -> "—" }
                Text(if (reading.value != null && hasStatus) (if (reading.active == true) "✓ " else "× ") + value else value,
                    color = tint, maxLines = 1, overflow = TextOverflow.Ellipsis,
                    fontSize = (textSize * 1.23f).sp, lineHeight = (textSize * 1.28f).sp,
                    fontWeight = androidx.compose.ui.text.font.FontWeight.SemiBold)
            }
            if (art.content != "icon")
                DeckLabel(tile.label, art, if (reading == null) textSize else textSize * .85f,
                    size.value * if (reading == null) .36f else .27f)
        }
        if (reading?.value != null && reading.unit == "%") {
            LinearProgressIndicator(progress = { (reading.value.toFloat() / 100).coerceIn(0f, 1f) },
                modifier = Modifier.align(Alignment.BottomCenter).padding(horizontal = padding, vertical = 2.dp)
                    .fillMaxWidth().height(3.dp), color = if (hasStatus) tint else Color(0xFF62CBFF),
                trackColor = Color(0xFF25455C))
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
        fun labelStyle(size: Int) = TextStyle(fontFamily = family, fontSize = size.sp,
            lineHeight = (size * 1.16f).sp, letterSpacing = 0.sp, textAlign = TextAlign.Center)
        val result = remember(label, widthPx, heightPx, maximum, family, density) {
            var fallback = "" to 5
            for (size in maximum.toInt().coerceAtLeast(5) downTo 5) {
                val style = labelStyle(size)
                val lines = (heightPx / with(density) { (size * 1.16f).sp.toPx() }).toInt().coerceIn(1, 2)
                fun fits(text: String) = !measure.measure(text, style = style, softWrap = false, maxLines = 1,
                    constraints = Constraints(maxWidth = (widthPx - 2).coerceAtLeast(0))).hasVisualOverflow
                val formatted = wrapLabel(label, lines, size == 5, ::fits)
                if (formatted != null) { fallback = formatted to size; break }
            }
            fallback
        }
        Text(result.first, Modifier.fillMaxWidth(), color = color(art.textColor), style = labelStyle(result.second),
            maxLines = 2, overflow = TextOverflow.Ellipsis)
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

internal fun color(text: String): Color = try { Color(parseColor(text)) } catch (_: IllegalArgumentException) { Color.White }

@Composable
internal fun TileMedia(id: String, art: TileArt, animate: Boolean, fps: Int, load: (String) -> File?) {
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
