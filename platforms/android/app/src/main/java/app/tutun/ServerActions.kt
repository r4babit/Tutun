package app.tutun

import android.content.ClipboardManager
import android.content.ClipData
import android.content.Context
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import org.json.JSONObject
import org.json.JSONArray

internal fun sortServers(list: List<Server>, sort: String, pings: Map<String,Int>) = when (sort) {
    "ping" -> list.sortedBy { pings[it.id]?.takeIf { ms -> ms > 0 } ?: Int.MAX_VALUE }
    "name" -> list.sortedBy { it.cleanName.lowercase() }
    else -> list
}

@Composable
internal fun GroupActions(id: String, layout: String, subs: List<Subscription>, hidden: List<Server>) {
    var menu by remember { mutableStateOf(false) }
    Box {
        IconButton(onClick = { menu = true }) { Icon(Icons.Default.MoreVert, tr("Вид и сортировка"), tint = C.text2) }
        DropdownMenu(menu, { menu = false }) {
            val flat = layout.startsWith("list:")
            val sort = layout.substringAfter(':')
            for ((key,label) in listOf("countries" to tr("По странам"), "list" to tr("Списком"))) {
                DropdownMenuItem(text = { Text((if (layout.startsWith(key)) "✓ " else "") + label) }, onClick = {
                    Repo.setLayout(id, key + ":" + if (key == "list" && sort == "count") "name" else sort); menu = false
                })
            }
            for ((key,label) in listOf("name" to tr("По имени"),"count" to tr("По числу серверов"),"ping" to tr("По задержке"),"provider" to tr("Как у провайдера"))) {
                if (flat && key == "count") continue
                DropdownMenuItem(text = { Text((if (key == sort) "✓ " else "") + label) }, onClick = { Repo.setLayout(id, layout.substringBefore(':') + ":" + key); menu = false })
            }
            val index = subs.indexOfFirst { it.id == id }
            if (index > 0) DropdownMenuItem(text = { Text("Переместить выше") }, onClick = { Repo.moveSubscription(id,-1); menu=false })
            if (index >= 0 && index < subs.lastIndex) DropdownMenuItem(text = { Text("Переместить ниже") }, onClick = { Repo.moveSubscription(id,1); menu=false })
            hidden.forEach { s -> DropdownMenuItem(text = { Text(tr("Показать") + " · " + s.cleanName) }, onClick = { Repo.showServer(s,true); menu=false }) }
        }
    }
}

private fun shareText(s: Server): String = s.sourceLink ?: if (s.usesSingBox) s.outbound else
    JSONObject().put("remarks",s.name).put("outbounds",JSONArray().put(JSONObject(s.outbound))).toString()

@Composable
internal fun ServerActions(s: Server) {
    val ctx = LocalContext.current
    var menu by remember { mutableStateOf(false) }
    var dialog by remember { mutableStateOf("") }
    var name by remember(s) { mutableStateOf(s.name) }
    var link by remember(s) { mutableStateOf(shareText(s)) }
    var error by remember { mutableStateOf("") }
    Box {
        IconButton(onClick = { menu = true }, modifier = Modifier.width(36.dp)) { Icon(Icons.Default.MoreVert,s.cleanName,tint=C.text2) }
        DropdownMenu(menu,{ menu=false }) {
            listOf("speed" to tr("Тест скорости"), "edit" to tr("Изменить…"),"copy" to tr("Скопировать ссылку"),"qr" to tr("Показать QR-код"),
                "hide" to tr("Скрыть"),"delete" to tr("Удалить")).forEach { (action,title) ->
                DropdownMenuItem(text={ Text(title) },onClick={
                    menu=false
                    when(action) {
                        "copy" -> { ctx.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Tutun", shareText(s))); Repo.message.value=tr("Ссылка скопирована") }
                        "hide" -> Repo.showServer(s,false)
                        "speed" -> SpeedProbe.start(ctx,s)
                        else -> { name=s.name; link=shareText(s); error=""; dialog=action }
                    }
                })
            }
        }
    }
    if(dialog=="qr") SubscriptionQrDialog(shareText(s)) { dialog="" }
    if(dialog=="delete") AlertDialog(onDismissRequest={dialog=""},text={Text(s.cleanName)},confirmButton={TextButton(onClick={Repo.deleteServer(s);dialog=""}){Text(tr("Удалить"))}},
        dismissButton={TextButton(onClick={dialog=""}){Text(tr("Отмена"))}})
    if(dialog=="edit") FullDialog(tr("Изменить…"),{dialog=""}) {
        LazyColumn { item {
            SettingField(tr("Название"),name){name=it}
            OutlinedTextField(link,{link=it},modifier=Modifier.fillMaxWidth(),label={Text("Ссылка / JSON")})
            if(error.isNotEmpty())Text(error,color=C.bad)
            PrimaryButton(tr("Сохранить"),Modifier.fillMaxWidth()) {
                try {
                    val parsed=if(link==shareText(s)) s else LinkParser.parseBatch(link,s.subId).servers.single()
                    Repo.editServer(s,parsed.copy(name=name.ifBlank { parsed.name }));dialog=""
                } catch(e:Exception){error=e.message.orEmpty().ifBlank { tr("Нет подходящих серверов") }}
            }
        } }
    }
}
