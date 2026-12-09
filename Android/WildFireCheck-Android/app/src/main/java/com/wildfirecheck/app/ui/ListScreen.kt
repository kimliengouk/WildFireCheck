package com.wildfirecheck.app.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.LocalFireDepartment
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.wildfirecheck.app.AppViewModel
import com.wildfirecheck.app.data.Dates
import com.wildfirecheck.app.data.Fire
import com.wildfirecheck.app.data.miles

/** Closest reported fires, nearest first. Tap one to see it on the map. Pull down to refresh. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ListScreen(vm: AppViewModel) {
    PullToRefreshBox(isRefreshing = vm.firesLoading, onRefresh = { vm.refreshFires() }, modifier = Modifier.fillMaxSize()) {
        LazyColumn(
            contentPadding = PaddingValues(12.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
            modifier = Modifier.fillMaxSize(),
        ) {
            item { LocationBar(vm) }
            item { SummaryCard(vm) }
            if (vm.fires.isNotEmpty()) {
                item {
                    Text("Closest reported fires", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold,
                        modifier = Modifier.padding(top = 6.dp, start = 4.dp))
                }
            }
            items(vm.fires, key = { it.id }) { fire -> FireRow(fire) { vm.show(fire) } }
            item {
                Text(
                    "Informational only. Always follow official evacuation orders, and call 911 in an emergency.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(8.dp),
                )
            }
        }
    }
}

@Composable
fun FireRow(fire: Fire, onClick: () -> Unit) {
    Surface(
        shape = RoundedCornerShape(16.dp), tonalElevation = 1.dp,
        modifier = Modifier.fillMaxWidth().clickable(onClickLabel = "Show on map", onClick = onClick),
    ) {
        Column(Modifier.padding(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(Icons.Filled.LocalFireDepartment, contentDescription = null, tint = if (fire.isNew) Brand.Danger else Brand.Ember)
                Spacer(Modifier.width(6.dp))
                Text(fire.name, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f), maxLines = 2)
                if (fire.isNew) { Pill("NEW", Brand.Danger); Spacer(Modifier.width(6.dp)) }
                Text(miles(fire.distance), fontWeight = FontWeight.SemiBold, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            fire.discovered?.let {
                Text(
                    "Discovered ${Dates.short(it)}" + (fire.zip?.let { z -> " · ZIP $z" } ?: ""),
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(top = 4.dp, bottom = 8.dp),
                )
            }
            StatsRow(fire)
        }
    }
}
