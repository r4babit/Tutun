package app.tutun

import android.app.Service
import android.content.Context
import android.content.Intent
import android.os.*
import java.net.*
import libv2ray.CoreCallbackHandler
import libv2ray.Libv2ray
import org.json.JSONObject
import org.json.JSONArray

class SpeedProbe : Service() {
    companion object {
        private var generation = 0L
        private var pending = false
        fun start(ctx: Context, server: Server) {
            if (pending) return
            val ticket = ++generation
            val result = object : ResultReceiver(Handler(Looper.getMainLooper())) {
                override fun onReceiveResult(resultCode: Int, data: Bundle?) {
                    if (generation != ticket || !pending) return
                    pending = false
                    Repo.message.value = if (resultCode == 1) server.cleanName + " · " + speed(data!!.getLong("bps")) else tr("Тест скорости") + " · " + tr("Ошибка")
                }
            }
            try {
                ctx.startService(Intent(ctx, SpeedProbe::class.java).putExtra("server",server.toJson().toString()).putExtra("result",result))
            } catch (e: Exception) {
                Repo.message.value = e.localizedMessage
                return
            }
            Handler(Looper.getMainLooper()).postDelayed({
                if (generation == ticket && pending) { pending = false; Repo.message.value = tr("Тест скорости") + " · " + tr("Ошибка") }
            }, 45000)
            pending = true; Repo.message.value = tr("Тест скорости") + "…"
        }
    }
    override fun onBind(intent: Intent?) = null
    @Suppress("DEPRECATION")
    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val result = intent?.getParcelableExtra<ResultReceiver>("result") ?: return START_NOT_STICKY
        Thread {
            var helper: SingBoxHelper.Running? = null
            val controller = Libv2ray.newCoreController(object : CoreCallbackHandler {
                override fun startup()=0L
                override fun shutdown()=0L
                override fun onEmitStatus(code:Long,msg:String?)=0L
            })
            try {
                val server=Server.from(JSONObject(intent.getStringExtra("server")!!))
                val loopback=InetAddress.getByName("127.0.0.1")
                fun port() = ServerSocket(0,1,loopback).use { it.localPort }
                val helperPort=if(server.usesSingBox) {
                    val hp=port()
                    val cm=getSystemService(android.net.ConnectivityManager::class.java)
                    val dns=SingBoxHelper.dnsServer(cm,null,"1.1.1.1")
                    helper=SingBoxHelper.start(SingBoxHelper.config(listOf(server),hp,dns)!!,hp,1,"speed")
                    hp
                } else null
                val local=port()
                val cfg=JSONObject(ConfigBuilder.probe(server,helperPort)).put("inbounds",JSONArray().put(JSONObject()
                    .put("listen","127.0.0.1").put("port",local).put("protocol","socks").put("settings",JSONObject())))
                controller.startLoop(cfg.toString(),-1)
                val proxy=Proxy(Proxy.Type.SOCKS,InetSocketAddress(loopback,local))
                val http=URL("https://speed.cloudflare.com/__down?bytes=50000000").openConnection(proxy) as HttpURLConnection
                http.connectTimeout=5000;http.readTimeout=5000
                try {
                    val rate=http.inputStream.use { input ->
                        val buffer=ByteArray(65536)
                        var total=0L
                        val start=SystemClock.elapsedRealtime()
                        while(SystemClock.elapsedRealtime()-start<12000){
                            val n=input.read(buffer);if(n<0)break
                            total+=n
                        }
                        require(total>0)
                        total*1000/(SystemClock.elapsedRealtime()-start).coerceAtLeast(1)
                    }
                    result.send(1,Bundle().apply { putLong("bps",rate) })
                } finally { http.disconnect() }
            } catch(e:Exception){result.send(0,null)}
            finally { runCatching { controller.stopLoop() };helper?.stop();stopSelf(startId) }
        }.start()
        return START_NOT_STICKY
    }
}
