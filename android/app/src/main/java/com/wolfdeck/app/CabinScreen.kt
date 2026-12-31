package com.wolfdeck.app

import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.*
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import java.io.File
import java.util.Locale
import java.util.UUID
import kotlin.math.*

private val outline = Color(0xff28465d)
private val positive = Color(0xff5ad6bb)
private val secondary = Color(0xffafc2d2)
private val light = Color(0xffe4f6ff)
private val cyan = Color(0xff62cbff)

@Composable
private fun localized(key: String?, fallback: String): String {
    val context = LocalContext.current
    val id = remember(key) {
        if (key == null || !key.matches(Regex("[A-Za-z_]+"))) 0
        else context.resources.getIdentifier("cabin_" + key.lowercase(Locale.ROOT), "string", context.packageName)
    }
    return if (id == 0) fallback else stringResource(id)
}

@Composable
private fun caption(reading: TileReading?): String {
    if (reading?.available != true) return "—"
    reading.value?.let {
        val number = java.text.DecimalFormat("#,##0.#", java.text.DecimalFormatSymbols(
            LocalContext.current.resources.configuration.locales[0])).format(it)
        val unit = reading.unit
        if (unit == "°") {
            val west = if (LocalContext.current.resources.configuration.locales[0].language == "es") "O" else "W"
            val direction = listOf("N", "NE", "E", "SE", "S", "S$west", west, "N$west")
            return "$number° " + direction[Math.floorMod((it / 45).roundToInt(), 8)]
        }
        return number + (if (unit == "%") "" else " ") + unit
    }
    return when (reading.status) {
        "NAV", "SCM" -> reading.status
        null -> when (reading.active) {
            true -> stringResource(R.string.cabin_state_active)
            false -> stringResource(R.string.cabin_state_inactive)
            null -> "—"
        }
        else -> localized("state_" + reading.status, "—")
    }
}

@Composable
private fun Symbol(shape: DeckIconShape?, tint: Color, side: Float) {
    if (shape == null) return
    Canvas(Modifier.size(side.dp)) {
        val factor = size.minDimension / shape.viewport
        scale(factor, factor, Offset.Zero) {
            drawPath(shape.outline, tint, style = Stroke(shape.strokeWidth, cap = StrokeCap.Round, join = StrokeJoin.Round))
            shape.fill?.let { drawPath(it, tint) }
        }
    }
}

@Composable
private fun Dial(label: String, tile: DeckTile, value: String, tint: Color, scale: Float, wide: Boolean) {
    val speed = tile.reading?.takeIf { it.available }?.value
    Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.SpaceEvenly,
        modifier = Modifier.fillMaxSize()) {
        Box(Modifier.fillMaxWidth().weight(1f)) {
            Canvas(Modifier.fillMaxSize()) {
                val r = min(size.width * .392f, size.height * .75f)
                val center = Offset(size.width / 2, (size.height + r) * .46f)
                fun arc(amount: Float, c: Color) {
                    drawArc(c, 180f, amount * 180f, false, center - Offset(r, r), Size(2*r, 2*r),
                        style = Stroke(.089f*r, cap = StrokeCap.Round))
                }
                arc(1f, Color(0xff243c50))
                if (speed != null) {
                    val fraction = (speed / 1700).coerceIn(0.0, 1.0)
                    if (fraction > 0) arc(fraction.toFloat(), tint)
                    val angle = Math.PI * fraction
                    val tip = center - Offset(cos(angle).toFloat() * r, sin(angle).toFloat() * r)
                    drawLine(light, center, tip, .029f*r, StrokeCap.Round)
                    drawCircle(tint, .054f*r, center)
                }
            }
            Text(label.uppercase(), Modifier.align(Alignment.Center).offset(y = (14*scale).dp),
                color = Color(0xff8dafc3), fontSize = max(10f, (if (wide) 20 else 18)*scale).sp)
            Text("0–1700 m/s", Modifier.align(Alignment.BottomEnd).padding(end = (16*scale).dp), color = secondary, fontSize = max(8f, 13*scale).sp)
        }
        Text(value, Modifier.padding(bottom = ((if (wide) 48 else 16)*scale).dp), color = color(tile.art.textColor),
            fontSize = (42*scale).sp, lineHeight = (46*scale).sp, fontWeight = FontWeight.Bold)
    }
}

@Composable
internal fun CabinScreen(state: DeckState, icons: Map<String, DeckIconShape>, fps: Int, asset: (String) -> File?,
    press: (DeckTile, Boolean) -> Unit, navigate: (Boolean) -> Unit, settings: () -> Unit, devices: () -> Unit,
    status: Int, hold: (DeckTile, UUID, Boolean) -> Unit, select: (String, String) -> Unit) {
    val grouped = remember(state.cells) { state.cells.values.sortedBy { it.slot }.groupBy { it.cabin?.group ?: "command" } }
    val playing = remember(state.cells) { state.cells.values.filter {
        it.art.asset?.substringAfterLast('.') in listOf("mp4", "webm", "gif")
    }.take(2).map { it.id } }
    BoxWithConstraints(Modifier.fillMaxSize().background(Color(0xff08121d))) {
        val screenWidth = maxWidth
        val context = LocalContext.current
        val aspect = maxWidth / maxHeight
        val split = aspect >= 1.2 && maxWidth >= 480.dp
        val wide = aspect >= 1.85 && maxWidth >= 620.dp
        val s = (if (split) min(maxWidth.value/1600, maxHeight.value/720) else maxWidth.value/720).coerceIn(.41f, 1.6f)
        val gap = 14*s
        val header = max(48f, 67*s)
        val inlineSelectors = maxWidth >= 540.dp
        val selectorsHeight = if (!inlineSelectors && state.profiles.isNotEmpty()) 48f else 0f
        val metrics = max(49f, 114*s)
        val command = max(48f, (if (split) 96 else 88)*s)
        val atc = max(48f, (if (split) 94 else 83)*s)
        val total = maxHeight.value - header - selectorsHeight - metrics - 24*s -
            (if (split) command + gap*2 else command*2 + gap*4)
        val panel = if (split) total else total * .49f
        val top = max(14f, 23*s) + 41*s
        val systems = (panel - top - atc) / (if (wide) 2 else 3) - 11*s
        val flight = max(if (wide) 130f else 185f, (if (split) panel else total - panel) - top)
        val dial = if (wide) flight else flight * .5f
        val instrument = (if (wide) flight else flight - dial) / 4

        @Composable
        fun label(text: String, size: Int, shade: Color = secondary, bold: Boolean = false, modifier: Modifier = Modifier) {
            val font = max(if (size <= 17) 9f else 10f, size*s)
            Text(text, modifier, fontSize = font.sp, lineHeight = (font*1.14f).sp, color = shade, textAlign = TextAlign.Center,
                fontWeight = if (bold) FontWeight.Bold else FontWeight.Normal)
        }
        @Composable
        fun rows(group: String, count: Int, height: Float, spacing: Float = 0f) {
            val rows = grouped[group].orEmpty().chunked(count)
            for ((index, row) in rows.withIndex()) {
                if (index > 0 && spacing > 0) Spacer(Modifier.height(spacing.dp))
                val ratio = if (row.size == 1) min(1f, (row.first().cabin?.width ?: 100) / 100f) else 1f
                Row(Modifier.fillMaxWidth(ratio), horizontalArrangement = Arrangement.spacedBy((if (group == "metric") gap else 11*s).dp)) {
                    for (tile in row) key(tile.id) {
                        val art = tile.art
                        val controls = group in listOf("system", "atc", "command")
                        val h = max(if (controls) 48f else 24f, height * (tile.cabin?.height ?: 100) / 100)
                        val tint = art.iconColor?.let(::color) ?: cyan
                        val text = color(art.textColor)
                        val stateTint = art.statusColor?.let(::color) ?: if (tile.reading?.active == true) positive else Color(0xff94a3b8)
                        val name = localized(tile.cabin?.labelKey?.removePrefix("Cabin_"), tile.label)
                        val value = caption(tile.reading)
                        val description = if (controls && !tile.authorized) stringResource(R.string.cabin_denied) else value
                        val shape = RoundedCornerShape((if (group == "metric") 13*s else 10*s).dp)
                        val mod = Modifier.weight((tile.cabin?.width ?: 100).toFloat()).clip(shape)
                            .background(Brush.verticalGradient(listOf(color(art.color), color(art.accent))))
                            .semantics { stateDescription = description }
                            .then(if (tile.momentary) Modifier.momentaryKey(tile, hold)
                            else if (tile.authorized || controls) Modifier.clickable {
                                if (tile.authorized) press(tile, false)
                                else android.widget.Toast.makeText(context, R.string.cabin_denied, android.widget.Toast.LENGTH_SHORT).show()
                            } else Modifier)
                            .heightIn(min = h.dp)
                        @Composable
                        fun icon(sideUnits: Int = if (group == "system") 35 else 44) {
                            if (art.content == "text") return
                            val side = sideUnits * s * art.iconSize / 44
                            if (art.asset != null) Box(Modifier.size(side.dp)) {
                                TileMedia(art.asset, art, tile.id in playing, fps, asset)
                            } else Symbol(icons[art.icon], tint, side)
                        }
                        @Composable
                        fun bar() {
                            Box(Modifier.fillMaxWidth().height((if (group == "metric") 6*s else 8*s).dp)
                                .clip(RoundedCornerShape(50)).background(outline)) {
                                val amount = tile.reading?.takeIf { it.available && it.unit == "%" }?.value ?: 0.0
                                Box(Modifier.fillMaxHeight().fillMaxWidth((amount/100).coerceIn(0.0,1.0).toFloat())
                                    .background(tint, RoundedCornerShape(50)))
                            }
                        }
                        when (group) {
                            "metric" -> Column(mod.padding(horizontal = (18*s).dp, vertical = (8*s).dp),
                                verticalArrangement = Arrangement.SpaceEvenly) {
                                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(3.dp)) {
                                    icon(22)
                                    label(name.uppercase(), 17, text.takeIf { it != light } ?: secondary)
                                }
                                label(value, 37, tint, true)
                                bar()
                            }
                            "system" -> Column(mod, horizontalAlignment = Alignment.CenterHorizontally,
                                verticalArrangement = Arrangement.SpaceEvenly) {
                                icon()
                                if (art.content != "icon") label(name, 20 * art.size / 18, text)
                                label(value, 15, stateTint)
                            }
                            "speed" -> Box(mod.height(h.dp)) {
                                Dial(name, tile, value, tint, s, wide)
                                icon(30)
                            }
                            "instrument" -> Column(mod.padding(horizontal = (6*s).dp), verticalArrangement = Arrangement.SpaceBetween) {
                                Spacer(Modifier.fillMaxWidth().height(1.dp).background(if ((index == 0) != wide) outline else Color.Transparent))
                                Row(Modifier.fillMaxWidth().weight(1f, fill = false), verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.SpaceBetween) {
                                    Row(Modifier.weight(1f, false), verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(3.dp)) {
                                        icon(26)
                                        label(name, 19, text.takeIf { it != light } ?: secondary)
                                    }
                                    label(value, 21, tint, true)
                                }
                                if (tile.reading?.unit == "%" || tile.cabin?.labelKey == "Cabin_boost") bar()
                                else Spacer(Modifier.height(1.dp))
                            }
                            else -> Row(mod.padding(horizontal = (if (group == "atc") 115*s else 29*s).dp),
                                verticalAlignment = Alignment.CenterVertically) {
                                icon()
                                Column(Modifier.weight(1f), horizontalAlignment = Alignment.CenterHorizontally) {
                                    if (art.content != "icon") label(name, (if (group == "atc") 24 else 20) * art.size / 18,
                                        text, group == "atc", Modifier.padding(end = (if (group == "atc") 44*s else 16*s).dp))
                                    if (group == "command" && value != "—")
                                        label(value, 14, stateTint)
                                }
                            }
                        }
                    }
                }
            }
        }
        @Composable
        fun panel(title: Int, modifier: Modifier, content: @Composable ColumnScope.() -> Unit) {
            val shape = RoundedCornerShape(gap.dp)
            Column(modifier.background(Color(0xff0b1420),shape).border(1.dp,outline,shape).padding((16*s).dp)) {
                label(stringResource(title), 19, Color(0xffb5c8d6))
                Spacer(Modifier.height((9*s).dp))
                content()
            }
        }
        @Composable
        fun ship(mod: Modifier) {
            panel(R.string.cabin_systems, mod) {
                rows("system", if (wide) 3 else 2, systems, 11*s)
                if (grouped.containsKey("atc")) Spacer(Modifier.height((11*s).dp))
                rows("atc", 1, atc, 11*s)
            }
        }
        @Composable
        fun instruments(mod: Modifier) {
            panel(R.string.cabin_instruments, mod) {
                if (wide && grouped.containsKey("speed") && grouped.containsKey("instrument")) {
                    Row {
                        Column(Modifier.weight(.52f)) { rows("speed", 1, dial) }
                        Spacer(Modifier.width(1.dp).height(flight.dp).background(outline))
                        Column(Modifier.weight(.48f).padding(start = gap.dp)) { rows("instrument", 1, instrument) }
                    }
                } else {
                    rows("speed", 1, dial)
                    rows("instrument", 1, instrument)
                }
            }
        }
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = (24*s).dp)) {
            Row(Modifier.fillMaxWidth().heightIn(min = header.dp), verticalAlignment = Alignment.CenterVertically) {
                Row(Modifier.weight(1f), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f, fill = false)) {
                        Text(stringResource(R.string.cabin_title), color = light, fontSize = max(10f, 27*s).sp,
                            fontWeight = FontWeight.Bold, maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
                        val vehicle = state.cells.values.firstNotNullOfOrNull { tile ->
                            tile.reading?.takeIf { it.available && (it.vehicleName != null || it.vehicleManufacturer != null) }
                        }
                        if (vehicle != null) {
                            val identity = listOfNotNull(vehicle.vehicleName, vehicle.vehicleManufacturer).distinct().joinToString(" · ")
                            Text(identity, color = secondary, fontSize = max(10f, 16*s).sp,
                                maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
                        }
                    }
                    if (inlineSelectors && state.profiles.isNotEmpty()) {
                        Spacer(Modifier.width(8.dp))
                        DeckSelectors(state, select)
                    }
                }
                if (state.previousPage || state.nextPage) {
                    val prev = stringResource(R.string.deck_previous_page)
                    val next = stringResource(R.string.deck_next_page)
                    IconButton({ navigate(true) }, Modifier.semantics { contentDescription = prev }, state.previousPage) { Text("‹",color = light) }
                    IconButton({ navigate(false) }, Modifier.semantics { contentDescription = next }, state.nextPage) { Text("›",color = light) }
                }
                val devicesName = stringResource(R.string.deck_devices)
                val settingsName = stringResource(R.string.deck_settings)
                val connected = status == R.string.lan_connected || status == R.string.lan_ack
                Box(Modifier.widthIn(min = 48.dp, max = screenWidth * .28f).heightIn(min = 48.dp)
                    .semantics { contentDescription = devicesName }.clickable(onClick = devices), contentAlignment = Alignment.Center) {
                    label(if (connected) "●  " + stringResource(R.string.cabin_connected) else stringResource(status),
                        18, if (connected) positive else secondary)
                }
                IconButton(settings, Modifier.semantics { contentDescription = settingsName }) {
                    Symbol(icons["cabin_settings"], Color(0xff9dbaca), 40*s)
                }
            }
            if (!inlineSelectors) DeckSelectors(state, select)
            rows("metric", if (screenWidth < 345.dp) 2 else 3, metrics, gap)
            val ship = grouped.keys.any { it == "system" || it == "atc" }
            val instruments = grouped.keys.any { it == "speed" || it == "instrument" }
            Spacer(Modifier.height(gap.dp))
            if (split && ship && instruments) {
                Row(horizontalArrangement = Arrangement.spacedBy(gap.dp)) {
                    ship(Modifier.weight(.489f))
                    instruments(Modifier.weight(.511f))
                }
            } else {
                if (ship) ship(Modifier.fillMaxWidth())
                if (ship && instruments) Spacer(Modifier.height(gap.dp))
                if (instruments) instruments(Modifier.fillMaxWidth())
            }
            Spacer(Modifier.height(gap.dp))
            rows("command", if (split) 4 else 2, command, gap)
            Spacer(Modifier.height((24*s).dp))
        }
    }
}
