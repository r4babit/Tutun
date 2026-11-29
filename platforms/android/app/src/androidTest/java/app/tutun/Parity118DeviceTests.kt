package app.tutun

import android.net.ConnectivityManager
import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.OsConstants
import android.system.StructPollfd
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Test
import org.json.JSONObject

class Parity118DeviceTests {
    @Test fun coresAcceptProviderDnsConfig() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val subscription = Subscription("one", "https://example.invalid", providerOptions = mapOf(
            "server-address-resolve-enable" to "1",
            "server-address-resolve-dns-domain" to "https://resolver.example.invalid/dns-query",
            "server-address-resolve-dns-ip" to "192.0.2.10"))
        val dns = requireNotNull(ProviderDns.from(subscription))
        val srv = LinkParser.parse("socks://vpn.example.invalid:1234")
        GeoUpdates.prepareCore(context)
        val raw = ConfigBuilder.build(listOf(srv), 0, Settings(), null, withTun = false, providerDns = dns)
        val parsed = JSONObject(raw)
        assertEquals(dns.ip, parsed.getJSONObject("dns").getJSONObject("hosts").getString(dns.url.host))
        val core = libv2ray.Libv2ray.newCoreController(object : libv2ray.CoreCallbackHandler {
            override fun startup() = 0L
            override fun shutdown() = 0L
            override fun onEmitStatus(code: Long, msg: String?) = 0L
        })
        try { core.startLoop(raw,-1); assertTrue(core.isRunning) } finally { core.stopLoop() }
        SingBoxHelper.init(context)
        val tuic = LinkParser.parse("tuic://11111111-2222-3333-4444-555555555555:demo@127.0.0.1:8443?sni=vpn.example.invalid")
        val port = java.net.ServerSocket(0).use { it.localPort }
        val config = requireNotNull(SingBoxHelper.config(listOf(tuic), port, "1.1.1.1", dns))
        SingBoxHelper.start(config, port, 1, "dns-config-test").stop()
    }

    @Test fun backupRestoresServersAndRejectsIncompleteFiles() {
        Repo.init(InstrumentationRegistry.getInstrumentation().targetContext)
        val original = Repo.backup()
        val server = LinkParser.parse("socks://127.0.0.1:12345#backup")
        try {
            val copy = JSONObject(original).put("servers", org.json.JSONArray().put(server.toJson()))
            Repo.restoreBackup(copy.toString())
            assertEquals(server.id, Repo.servers.value.single().id)
            assertTrue(runCatching { Repo.restoreBackup(copy.apply { remove("subs") }.toString()) }.isFailure)
            assertEquals(server.id, Repo.servers.value.single().id)
            Repo.pings.value = mapOf(server.id to -1)
            Repo.removeUnreachable()
            assertTrue(Repo.servers.value.isEmpty())
        } finally { Repo.restoreBackup(original) }
    }

    @Test fun monitorForwardsPacketsAndCountsBytes() {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val tun = ParcelFileDescriptor.createSocketPair()
        val monitor = ConnectionMonitor(tun[0],ctx.getSystemService(ConnectivityManager::class.java),Int::toString,{})
        val packet = ByteArray(28).apply {
            this[0]=0x45;this[3]=28;this[9]=17;this[12]=10;this[15]=1;this[16]=1;this[19]=1
            this[20]=12;this[21]=34;this[23]=53
        }
        val core = ParcelFileDescriptor.fromFd(monitor.coreFd)
        fun read(fd:ParcelFileDescriptor):ByteArray {
            val poll=StructPollfd().apply { this.fd=fd.fileDescriptor;events=OsConstants.POLLIN.toShort() }
            assertEquals(1,Os.poll(arrayOf(poll),3000))
            val data=ByteArray(28)
            assertEquals(data.size,Os.read(fd.fileDescriptor,data,0,data.size))
            return data
        }
        try {
            monitor.start()
            Os.write(tun[1].fileDescriptor,packet,0,packet.size)
            assertArrayEquals(packet,read(core))
            val reply=packet.copyOf()
            packet.copyInto(reply,12,16,20);packet.copyInto(reply,16,12,16)
            packet.copyInto(reply,20,22,24);packet.copyInto(reply,22,20,22)
            Os.write(core.fileDescriptor,reply,0,reply.size)
            assertArrayEquals(reply,read(tun[1]))
            val flow=monitor.active().single()
            assertEquals(28L,flow.up);assertEquals(28L,flow.down)
            monitor.block(flow.key)
            Os.write(tun[1].fileDescriptor,packet,0,packet.size)
            val poll=StructPollfd().apply { fd=core.fileDescriptor;events=OsConstants.POLLIN.toShort() }
            assertEquals(0,Os.poll(arrayOf(poll),300))
        } finally {monitor.stop();core.close();tun.forEach { it.close() }}
    }

    @Test fun routeExclusionsAndAuthenticatedProxySettingsSurviveReload(){
        val s=Settings(lanEnabled=true,lanAddress="192.168.10.1",lanUser="demo",lanPassword="pass",
            bypassIPs=listOf("10.0.0.0/8"),proxyIPs=listOf("192.0.2.5/32"),domainStrategy="AsIs",sniffing=false,
            fragment=true,fragmentLength="80-100",noise=true)
        assertEquals(s,Settings.from(s.toJson()))
        val routes=IPv4Routes.included(s.bypassIPs)
        fun routesAddress(address:String):Boolean {
            val ip=IPv4Routes.prefix(address).first
            return routes.any { (base,bits) -> val n=IPv4Routes.prefix(base).first; ip in n until n+(1L shl (32-bits)) }
        }
        assertFalse(routesAddress("10.1.2.3"));assertTrue(routesAddress("1.1.1.1"))
        val srv=LinkParser.parse("socks://127.0.0.1:12345#demo")
        val json=JSONObject(ConfigBuilder.build(listOf(srv),0,s,null))
        val lan=json.getJSONArray("inbounds").mapObjects { it }.filter { it.getString("tag").startsWith("lan-") }
        assertEquals(2,lan.size)
        assertTrue(lan.all { it.getString("listen")==s.lanAddress && it.getJSONObject("settings").getJSONArray("accounts").getJSONObject(0).getString("pass")=="pass" })
        assertTrue(json.getJSONObject("routing").getJSONArray("rules").mapObjects { it }.any { "192.0.2.5/32" in it.strings("ip") })
        assertFalse(json.getJSONArray("inbounds").getJSONObject(0).getJSONObject("sniffing").getBoolean("enabled"))
    }
}
