package app.tutun

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import java.io.File

internal enum class UpdateStep { Idle, Checking, Current, Available, Downloading, Ready, Installer, Error }
internal data class UpdateStatus(val step: UpdateStep = UpdateStep.Idle, val version: String? = null,
    val received: Long = 0, val total: Long = 0, val apk: File? = null, val error: String = "", val notes: String = "")

internal object UpdateSession {
    val status = MutableStateFlow(UpdateStatus())
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var job: Job? = null

    fun check(ctx: Context, automatic: Boolean = false) {
        val prefs = ctx.getSharedPreferences("release-check", Context.MODE_PRIVATE)
        val days = prefs.getInt("days", 7)
        if (automatic && (!prefs.getBoolean("auto", true) || System.currentTimeMillis() - prefs.getLong("last", 0) < days * 86400000L)) return
        if (job?.isActive == true || automatic && status.value.step !in listOf(UpdateStep.Idle, UpdateStep.Current, UpdateStep.Error)) return
        status.value = UpdateStatus(UpdateStep.Checking)
        job = scope.launch {
            try {
                val release = ReleaseUpdates.latest()
                val version = release?.version
                prefs.edit().putLong("last", System.currentTimeMillis()).apply()
                val cached = version?.let { ReleaseUpdates.cached(ctx, it) }
                status.value = when {
                    cached != null -> UpdateStatus(UpdateStep.Installer, version, apk = cached, notes = release?.notes.orEmpty())
                    version != null -> UpdateStatus(UpdateStep.Available, version, notes = release.notes)
                    else -> UpdateStatus(UpdateStep.Current)
                }
            } catch (e: Exception) { status.value = UpdateStatus(UpdateStep.Error, error = e.localizedMessage.orEmpty()) }
        }
    }

    fun download(ctx: Context) {
        val version = status.value.version ?: return
        if (job?.isActive == true) return
        val downloading = status.value.copy(step = UpdateStep.Downloading, received = 0, total = 0, error = "")
        status.value = downloading
        job = scope.launch {
            try {
                val apk = ReleaseUpdates.download(ctx.applicationContext, version) { received, total ->
                    status.value = downloading.copy(received = received, total = total)
                }
                status.value = downloading.copy(step = UpdateStep.Ready, apk = apk)
            } catch (e: Exception) { status.value = downloading.copy(step = UpdateStep.Error, error = e.localizedMessage.orEmpty()) }
        }
    }
    fun openInstaller(act: MainActivity) {
        val state = status.value
        val apk = state.apk ?: return
        try {
            if (!act.packageManager.canRequestPackageInstalls()) {
                status.value = state.copy(step = UpdateStep.Installer)
                act.updatePermission.launch(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.fromParts("package", act.packageName, null)))
                return
            }
            val uri = FileProvider.getUriForFile(act, act.packageName + ".updates", apk)
            status.value = state.copy(step = UpdateStep.Installer)
            act.startActivity(Intent(Intent.ACTION_INSTALL_PACKAGE, uri).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION))
        } catch (e: Exception) { status.value = state.copy(step = UpdateStep.Error, error = e.localizedMessage.orEmpty()) }
    }

}

@Composable
internal fun ReleaseCard(act: MainActivity) {
    val state by UpdateSession.status.collectAsState()
    val prefs = remember { act.getSharedPreferences("release-check", Context.MODE_PRIVATE) }
    var auto by remember { mutableStateOf(prefs.getBoolean("auto", true)) }
    var days by remember { mutableIntStateOf(prefs.getInt("days", 7)) }
    Column(Modifier.padding(14.dp)) {
        val text = when (state.step) {
            UpdateStep.Idle -> ""
            UpdateStep.Checking -> tr("Проверяю…")
            UpdateStep.Current -> tr("У вас последняя версия")
            UpdateStep.Available -> tr("Доступна версия %@", state.version.orEmpty())
            UpdateStep.Downloading -> tr("Загрузка") + " · " + bytes(state.received) +
                if (state.total > 0) " / " + bytes(state.total) + " (" + state.received * 100 / state.total + "%)" else ""
            UpdateStep.Ready -> "APK загружен · " + state.version
            UpdateStep.Installer -> "APK загружен · подтвердите установку в Android"
            UpdateStep.Error -> state.error
        }
        if (text.isNotEmpty()) Text(text, color = C.text2)
        if (state.notes.isNotBlank()) {
            Text(tr("Что нового"), style = MaterialTheme.typography.labelMedium)
            Text(state.notes, color = C.text2)
        }
        if (state.step == UpdateStep.Downloading && state.total > 0)
            LinearProgressIndicator(progress = { (state.received.toFloat() / state.total).coerceIn(0f,1f) }, modifier = Modifier.fillMaxWidth())
        else if (state.step == UpdateStep.Downloading || state.step == UpdateStep.Checking) LinearProgressIndicator()
        val busy = state.step in listOf(UpdateStep.Checking, UpdateStep.Downloading)
        PrimaryButton(if (state.step == UpdateStep.Downloading) tr("Загрузка") else if (state.step == UpdateStep.Checking) tr("Проверяю…") else if (state.apk != null) "Открыть установщик" else if (state.version != null) tr("Установить и перезапустить") else tr("Проверить обновления"),
            Modifier.fillMaxWidth(), enabled = !busy) {
            if (state.apk != null) UpdateSession.openInstaller(act) else if (state.version == null) UpdateSession.check(act.applicationContext)
            else UpdateSession.download(act.applicationContext)
        }
        SwitchRow(tr("Проверять автоматически"), auto) { auto = it; prefs.edit().putBoolean("auto", it).apply() }
        if (auto) ChoiceRow(tr("Как часто"), days, listOf(1,7,14,30), { when (it) { 1 -> tr("Раз в день"); 7 -> tr("Раз в неделю"); 14 -> tr("Раз в 2 недели"); else -> tr("Раз в месяц") } }) {
            days = it; prefs.edit().putInt("days", it).apply()
        }
    }
}

@Composable
internal fun HomeUpdateBanner(act: MainActivity) {
    val state by UpdateSession.status.collectAsState()
    when (state.step) {
        UpdateStep.Available -> SecondaryButton(tr("Доступна версия %@", state.version.orEmpty()) + " · " + tr("Обновить"), Modifier.fillMaxWidth()) {
            UpdateSession.download(act.applicationContext)
        }
        UpdateStep.Downloading -> DownloadStrip()
        UpdateStep.Ready, UpdateStep.Installer -> TextButton(onClick = { UpdateSession.openInstaller(act) }) {
            Text("Открыть установщик")
        }
        UpdateStep.Error -> if (state.version != null) {
            Text(state.error, color = C.bad)
            TextButton(onClick = { UpdateSession.download(act.applicationContext) }) { Text(tr("Повторить")) }
        }
        else -> Unit
    }
}

@Composable
internal fun DownloadStrip() {
    val state by UpdateSession.status.collectAsState()
    if (state.step == UpdateStep.Downloading) {
        val percent = if (state.total > 0) " · " + (state.received * 100 / state.total) + "%" else ""
        Text(tr("Загрузка") + " · " + bytes(state.received) + percent, color = C.text2)
        if (state.total > 0) LinearProgressIndicator(progress = { (state.received.toFloat() / state.total).coerceIn(0f,1f) }, modifier = Modifier.fillMaxWidth())
        else LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
    }
}
