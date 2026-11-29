package app.tutun

import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.launch
import kotlinx.coroutines.delay
import org.json.JSONObject

@Composable
internal fun ConnectionsDialog(close: () -> Unit) {
    var rows by remember { mutableStateOf(emptyList<ConnectionMonitor.Flow>()) }
    var filter by remember { mutableStateOf("") }
    LaunchedEffect(Unit) { while(true){ rows=ConnectionMonitor.current?.active().orEmpty(); delay(1000) } }
    FullDialog(tr("Соединения"),close) {
        SettingField(tr("Сайт или приложение"),filter){filter=it}
        if(ConnectionMonitor.current==null) Hint("Включите монитор соединений и примените изменения при подключении VPN.")
        if(rows.isNotEmpty()) TextButton(onClick={ val monitor=ConnectionMonitor.current; rows.forEach { monitor?.block(it.key) } }) { Text("Блокировать все на 2 минуты") }
        LazyColumn {
            items(rows.filter { it.app.contains(filter,true) || ConnectionMonitor.ip(it.key.remote).contains(filter) },key={it.key.toString()}) { flow ->
                val k=flow.key
                Card {
                    Text(ConnectionMonitor.ip(k.remote)+":"+k.remotePort, color=C.text2)
                    Text((if(k.proto==6)"TCP" else "UDP")+" · "+flow.app+" · ↑ "+bytes(flow.up)+" ↓ "+bytes(flow.down), color=C.text3)
                    TextButton(onClick={ConnectionMonitor.current?.block(k)}) { Text("Блокировать на 2 минуты") }
                }
            }
        }
    }
}

@Composable
internal fun DiagnosticExport(){
    val ctx=LocalContext.current
    val launcher=rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/json")) { uri ->
        if(uri!=null) runCatching {
            val report=JSONObject().put("version",BuildConfig.VERSION_NAME).put("build",BuildConfig.VERSION_CODE)
                .put("androidApi",Build.VERSION.SDK_INT).put("vpn",VpnState.status.value.name)
                .put("core",libv2ray.Libv2ray.checkVersionX()).put("servers",Repo.servers.value.size)
                .put("subscriptions",Repo.subs.value.size).put("routes",Repo.appliedSettings.value.routingMode)
                .put("geodataUpdated",GeoUpdates.updated.value).put("update",UpdateSession.status.value.step.name)
            requireNotNull(ctx.contentResolver.openOutputStream(uri)).bufferedWriter().use { it.write(report.toString(2)) }
        }.onFailure { Repo.message.value=it.localizedMessage }
    }
    SecondaryButton(tr("Сохранить диагностический отчёт…"),Modifier.fillMaxWidth()){ launcher.launch("Tutun-diagnostics.json") }
}

@Composable
internal fun BackupButtons() {
    val resolver = LocalContext.current.contentResolver
    val scope = rememberCoroutineScope()
    var export by remember { mutableStateOf(false) }
    var importing by remember { mutableStateOf<android.net.Uri?>(null) }
    val create = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/json")) { uri ->
        if (uri != null) scope.launch {
            runCatching {
                val json = Repo.backup()
                kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                    requireNotNull(resolver.openOutputStream(uri, "wt")).bufferedWriter().use { it.write(json) }
                }
            }.onFailure { Repo.message.value = it.localizedMessage }
        }
    }
    val open = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { importing = it }
    Text(tr("Резервная копия"), color = C.text2)
    SecondaryButton(tr("Сохранить в файл…"), Modifier.fillMaxWidth()) { export = true }
    SecondaryButton(tr("Восстановить из файла…"), Modifier.fillMaxWidth()) { open.launch(arrayOf("application/json", "text/plain")) }
    if (export || importing != null) AlertDialog(onDismissRequest = { export = false; importing = null },
        title = { Text(if (export) "Сохранить резервную копию?" else "Восстановить из копии?") },
        text = { Text(if (export) tr("В резервной копии — ссылки подписок и ключи серверов. Храните её как пароль и никому не отправляйте.")
            else "Серверы, подписки и настройки будут заменены данными из файла.") },
        confirmButton = { TextButton(onClick = {
            val uri = importing
            if (export) create.launch("Tutun-backup.json")
            if (uri != null) scope.launch {
                runCatching {
                    val text = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                        requireNotNull(resolver.openInputStream(uri)).use { input ->
                            val buffer = ByteArray(8192)
                            val data = java.io.ByteArrayOutputStream()
                            while (true) {
                                val n = input.read(buffer)
                                if (n < 0) break
                                require(data.size() + n <= 32 * 1024 * 1024) { "Файл больше 32 МБ" }
                                data.write(buffer, 0, n)
                            }
                            data.toString("UTF-8")
                        }
                    }
                    Repo.restoreBackup(text)
                    Repo.message.value = "Данные восстановлены"
                }.onFailure { Repo.message.value = it.localizedMessage }
            }
            export = false; importing = null
        }) { Text(if (export) "Сохранить" else "Восстановить") } },
        dismissButton = { TextButton(onClick = { export = false; importing = null }) { Text(tr("Отмена")) } })
}
