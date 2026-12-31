package com.wolfdeck.app

import org.json.JSONObject
import java.util.UUID

private fun JSONObject.vehicleText(field: String): String? =
    (opt(field) as? String)?.takeIf { value ->
        value.isNotBlank() && value.length <= 128 && value.none { it.isISOControl() }
    }

internal data class TileArt(
    val color: String, val accent: String, val textColor: String, val font: String, val size: Int,
    val textPosition: String, val fit: String, val scale: Int, val x: Int, val y: Int, val asset: String?,
    val icon: String? = null, val iconColor: String? = null, val iconSize: Int = 44,
    val content: String? = null, val assetIcon: Boolean = false, val statusColor: String? = null
)

internal data class TileReading(val available: Boolean, val value: Double?, val unit: String, val active: Boolean?,
    val status: String? = null, val vehicleName: String? = null, val vehicleManufacturer: String? = null)
internal data class CabinWidget(val group: String, val labelKey: String?, val height: Int, val width: Int)
internal data class DeckTile(val id: UUID, val slot: Int, val label: String, val art: TileArt,
    val reading: TileReading? = null, val cabin: CabinWidget? = null, val authorized: Boolean = false,
    val momentary: Boolean = false)

internal data class DeckProfileChoice(val id: UUID, val name: String)

internal data class DeckState(
    val revision: String, val profile: String, val page: String, val rows: Int, val columns: Int,
    val gap: Int, val cells: Map<UUID, DeckTile>, val rectangular: Boolean = false,
    val automatic: Boolean = false, val previousPage: Boolean = false, val nextPage: Boolean = false, val isCabin: Boolean = false,
    val profileId: UUID? = null, val profiles: List<DeckProfileChoice> = emptyList(),
    val canShowClassic: Boolean = false, val canShowCabin: Boolean = false
) {
    companion object {
        fun read(data: JSONObject, prior: DeckState?): DeckState {
            val rows = data.getInt("rows")
            val columns = data.getInt("columns")
            val gap = data.getInt("gap")
            require(rows in 1..8 && columns in 1..8 && rows * columns <= 48 && gap in 0..24)
            val cells = if (data.getBoolean("reset")) mutableMapOf() else checkNotNull(prior).cells.toMutableMap()
            val removed = data.getJSONArray("removed")
            val updates = data.getJSONArray("cells")
            require(removed.length() <= 48 && updates.length() <= 48)
            for (i in 0 until removed.length()) cells.remove(UUID.fromString(removed.getString(i)))
            for (i in 0 until updates.length()) {
                val value = updates.getJSONObject(i)
                val id = UUID.fromString(value.getString("id"))
                val style = value.getJSONObject("art")
                val asset = if (style.isNull("asset")) null else style.getString("asset").takeIf(MediaCache::validId)
                val art = TileArt(style.getString("color"), style.getString("accent"), style.getString("textColor"),
                    style.getString("font"), style.getInt("size").coerceIn(10, 42), style.getString("textPosition"),
                    style.getString("fit"), style.getInt("scale").coerceIn(50, 200),
                    style.getInt("x").coerceIn(-100, 100), style.getInt("y").coerceIn(-100, 100), asset,
                    style.optString("icon", "").takeIf { it.matches(Regex("[a-z0-9_]{1,32}")) },
                    style.optString("iconColor", "").takeIf { it.startsWith("#") },
                    style.optInt("iconSize", 44).coerceIn(20, 65),
                    style.optString("content", "").takeIf { it == "icon" || it == "text" }, style.optBoolean("assetIcon"),
                    style.optString("statusColor", "").takeIf { it.matches(Regex("#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?")) })
                val slot = value.getInt("slot")
                require(slot in 0 until rows * columns)
                val reading = value.optJSONObject("reading")?.let {
                    TileReading(it.getBoolean("available"), it.optDouble("value").takeIf(Double::isFinite),
                        it.optString("unit").take(10), if (it.isNull("active")) null else it.getBoolean("active"),
                        if (it.isNull("status")) null else it.getString("status").takeIf { key -> key.matches(Regex("[A-Za-z]{1,16}")) },
                        it.vehicleText("vehicleName"), it.vehicleText("vehicleManufacturer"))
                }
                val cabin = value.optJSONObject("cabin")?.let {
                    CabinWidget(it.optString("group", "command"), it.optString("labelKey", "").takeIf { key -> key.startsWith("Cabin_") },
                        it.optInt("height", 100).coerceIn(75, 180), it.optInt("width", 100).coerceIn(75, 180))
                }
                cells[id] = DeckTile(id, slot, value.getString("label").take(60), art, reading, cabin,
                    value.optBoolean("authorized"), value.optBoolean("momentary"))
            }
            require(cells.size <= rows * columns && cells.values.map { it.slot }.distinct().size == cells.size)
            val profiles = data.optJSONArray("profiles")?.let { choices ->
                require(choices.length() in 1..16)
                List(choices.length()) { index ->
                    val choice = choices.getJSONObject(index)
                    DeckProfileChoice(UUID.fromString(choice.getString("id")), choice.getString("name").take(60))
                }
            }.orEmpty()
            val profileId = if (profiles.isEmpty()) null else UUID.fromString(data.getString("profileId"))
            require(profiles.isEmpty() || profiles.any { it.id == profileId })
            return DeckState(data.getString("revision").also { require(it.length <= 64) },
                data.getString("profileName").take(60), data.getString("pageName").take(60), rows, columns, gap, cells,
                data.optBoolean("rectangular"), data.optBoolean("automatic"),
                data.optBoolean("previousPage"), data.optBoolean("nextPage"), data.optBoolean("isCabin"),
                profileId, profiles, data.optBoolean("canShowClassic"), data.optBoolean("canShowCabin"))
        }
    }
}
