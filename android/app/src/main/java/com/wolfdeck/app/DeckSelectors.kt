package com.wolfdeck.app

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

@Composable
internal fun DeckSelectors(state: DeckState, select: (String, String) -> Unit) {
    if (state.profiles.isEmpty()) return
    var menu by remember(state.profileId, state.isCabin) { mutableStateOf<String?>(null) }
    val classicLabel = stringResource(R.string.deck_mode_classic)
    val cabinLabel = stringResource(R.string.deck_mode_cabin)
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box {
            SelectorButton(stringResource(R.string.deck_select_profile)) { menu = "profile" }
            DropdownMenu(expanded = menu == "profile", onDismissRequest = { menu = null },
                containerColor = MaterialTheme.colorScheme.surface,
                modifier = Modifier.widthIn(max = 280.dp).heightIn(max = 220.dp)) {
                state.profiles.forEach { profile ->
                    SelectorItem(profile.name, profile.id == state.profileId) {
                        menu = null
                        if (profile.id != state.profileId) select("profile", profile.id.toString())
                    }
                }
            }
        }
        Box {
            SelectorButton(stringResource(R.string.deck_select_mode)) { menu = "mode" }
            DropdownMenu(expanded = menu == "mode", onDismissRequest = { menu = null },
                containerColor = MaterialTheme.colorScheme.surface) {
                SelectorItem(classicLabel, !state.isCabin, state.canShowClassic) {
                    menu = null
                    if (state.isCabin) select("mode", "classic")
                }
                SelectorItem(cabinLabel, state.isCabin, state.canShowCabin) {
                    menu = null
                    if (!state.isCabin) select("mode", "cabin")
                }
            }
        }
    }
}

@Composable
private fun SelectorButton(label: String, open: () -> Unit) {
    TextButton(onClick = open, modifier = Modifier.heightIn(min = 48.dp),
        contentPadding = PaddingValues(horizontal = 8.dp)) {
        Text("$label  ▾", style = MaterialTheme.typography.labelMedium)
    }
}

@Composable
private fun SelectorItem(label: String, current: Boolean, available: Boolean = true, choose: () -> Unit) {
    DropdownMenuItem(text = { Text(label, maxLines = 1, overflow = TextOverflow.Ellipsis) },
        modifier = Modifier.semantics { selected = current }, enabled = available,
        trailingIcon = if (current) { { Text("✓", color = MaterialTheme.colorScheme.primary) } } else null,
        onClick = choose)
}
