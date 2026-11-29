package app.tutun

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.text.input.PasswordVisualTransformation
import java.net.NetworkInterface
import java.net.Inet4Address

@Composable
internal fun IpRulesCard(s: Settings) {
    var edit by remember { mutableStateOf(false) }
    Card { NavRow(tr("IP-адреса"), "") { edit = true } }
    if (edit) FullDialog(tr("IP-адреса"), { edit = false }) {
        androidx.compose.foundation.lazy.LazyColumn {
            val fields = listOf(tr("Всегда через VPN") to s.proxyIPs, tr("Всегда напрямую") to s.directIPs,
                tr("Блокировать") to s.blockIPs, tr("Мимо туннеля целиком") to s.bypassIPs)
            fields.forEachIndexed { index, (title, values) -> item {
                var text by remember { mutableStateOf(values.joinToString("\n")) }
                OutlinedTextField(text, { input ->
                    text = input
                    val lines = input.lines().map(String::trim).filter(String::isNotEmpty)
                    Repo.updateSettings { when (index) {
                        0 -> it.copy(proxyIPs = lines)
                        1 -> it.copy(directIPs = lines)
                        2 -> it.copy(blockIPs = lines)
                        else -> it.copy(bypassIPs = lines)
                    } }
                }, label = { Text(title) }, modifier = Modifier.fillMaxWidth().padding(6.dp))
            } }
            item { PrimaryButton(tr("Сохранить"), Modifier.fillMaxWidth()) { edit = false } }
        }
    }
}

@Composable
internal fun NetworkOptions(s: Settings) {
    Card {
        ChoiceRow(tr("Как сопоставлять домены"), s.domainStrategy, listOf("AsIs","IPIfNonMatch","IPOnDemand"), { it }) { v -> Repo.updateSettings { it.copy(domainStrategy = v) } }
        SwitchRow(tr("Определять сайты по трафику (sniffing)"), s.sniffing) { v -> Repo.updateSettings { it.copy(sniffing = v) } }
        if (s.fragment) {
            SettingField(tr("Пакеты"), s.fragmentPackets) { v -> Repo.updateSettings { it.copy(fragmentPackets = v) } }
            SettingField(tr("Длина, байт"), s.fragmentLength) { v -> Repo.updateSettings { it.copy(fragmentLength = v) } }
            SettingField(tr("Интервал, мс"), s.fragmentInterval) { v -> Repo.updateSettings { it.copy(fragmentInterval = v) } }
        }
        SwitchRow(tr("Шумовые пакеты"), s.noise) { v -> Repo.updateSettings { it.copy(noise = v) } }
        if (s.noise) {
            SettingField(tr("Тип"), s.noiseType) { v -> Repo.updateSettings { it.copy(noiseType = v) } }
            SettingField(tr("Пакеты"), s.noisePacket) { v -> Repo.updateSettings { it.copy(noisePacket = v) } }
            SettingField(tr("Интервал, мс"), s.noiseDelay) { v -> Repo.updateSettings { it.copy(noiseDelay = v) } }
        }
        SwitchRow(tr("Раздавать VPN другим устройствам"), s.lanEnabled) { v -> Repo.updateSettings { it.copy(lanEnabled = v) } }
        if (s.lanEnabled) {
            val addresses = remember { runCatching { NetworkInterface.getNetworkInterfaces().toList().filter { it.isUp && !it.isLoopback && !it.name.startsWith("tun") }
                .flatMap { it.inetAddresses.toList() }.filterIsInstance<Inet4Address>().filter { it.isSiteLocalAddress }.mapNotNull { it.hostAddress } }.getOrDefault(emptyList()) }
            if (addresses.isEmpty()) Hint("Подключите телефон к локальной сети")
            else ChoiceRow("IP телефона", s.lanAddress, addresses, { it.ifBlank { tr("Выбрать") } }) { v -> Repo.updateSettings { it.copy(lanAddress = v) } }
            NumberChoiceRow(tr("SOCKS-порт"), s.lanSocks, listOf(10809,1080), 1024..65535, Int::toString) { v -> Repo.updateSettings { it.copy(lanSocks = v) } }
            NumberChoiceRow(tr("HTTP-порт"), s.lanHttp, listOf(10810,8080), 1024..65535, Int::toString) { v -> Repo.updateSettings { it.copy(lanHttp = v) } }
            SettingField(tr("Логин"), s.lanUser) { v -> Repo.updateSettings { it.copy(lanUser = v) } }
            OutlinedTextField(s.lanPassword, { v -> Repo.updateSettings { it.copy(lanPassword = v) } }, label = { Text(tr("Пароль")) },
                singleLine = true, visualTransformation = PasswordVisualTransformation(), modifier = Modifier.fillMaxWidth().padding(12.dp))
        }
    }
}
