package app.tutun

import android.net.ConnectivityManager
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.system.Os
import android.system.OsConstants
import android.system.StructPollfd
import java.net.InetSocketAddress
import java.io.FileDescriptor
import java.util.concurrent.atomic.AtomicBoolean

/** The tracker exists only while monitoring is enabled. Packet bodies are never retained. */
internal class ConnectionMonitor(private val tun: ParcelFileDescriptor, private val cm: ConnectivityManager,
                                 private val appName: (Int) -> String, private val failed: () -> Unit) {
    data class Key(val local: Int, val port: Int, val remote: Int, val remotePort: Int, val proto: Int)
    data class Flow(val key: Key, val app: String, var up: Long, var down: Long, var last: Long)
    private val flows = LinkedHashMap<Key,Flow>(128,0.75f,true)
    private val blocked = mutableMapOf<Key,Long>()
    private val closed = AtomicBoolean(false)
    private val pipe = run {
        val first = FileDescriptor()
        val second = FileDescriptor()
        Os.socketpair(OsConstants.AF_UNIX, OsConstants.SOCK_DGRAM, 0, first, second)
        try { arrayOf(ParcelFileDescriptor.dup(first), ParcelFileDescriptor.dup(second)) }
        finally { Os.close(first); Os.close(second) }
    }
    val coreFd get() = pipe[1].fd
    private val thread = Thread(::pump,"tutun-flow-monitor")

    fun start() = thread.start()
    fun stop() {
        closed.set(true)
        runCatching { Os.shutdown(pipe[0].fileDescriptor, OsConstants.SHUT_RDWR) }
        thread.join(1000)
        pipe.forEach { runCatching { it.close() } }
    }
    @Synchronized fun active(): List<Flow> {
        val now = SystemClock.elapsedRealtime()
        flows.entries.removeAll { now-it.value.last > 120000 }
        return flows.values.map { it.copy() }.asReversed()
    }
    @Synchronized fun block(key: Key) { flows.remove(key); blocked[key]=SystemClock.elapsedRealtime() }
    private fun pump() {
        try {
            val os=tun.fileDescriptor
            val core=pipe[0].fileDescriptor
            val poll=arrayOf(os,core).map { fd -> StructPollfd().apply { this.fd=fd; events=OsConstants.POLLIN.toShort() } }.toTypedArray()
            val packet=ByteArray(65535)
            while(!closed.get()) {
                if(Os.poll(poll,250)==0)continue
                poll.forEachIndexed { i, p ->
                    if (p.revents.toInt() and (OsConstants.POLLERR or OsConstants.POLLHUP or OsConstants.POLLNVAL) != 0)
                        throw java.io.IOException("Tunnel closed")
                    if(p.revents.toInt() and OsConstants.POLLIN != 0) {
                        val n=Os.read(p.fd,packet,0,packet.size)
                        if(n<=0)throw java.io.IOException("Tunnel closed")
                        if(record(packet,n,i==0)) Os.write(if(i==0)core else os,packet,0,n)
                    }
                }
            }
        } catch(e:Exception){ if(!closed.get())failed() }
    }
    private fun record(b: ByteArray,n:Int,out:Boolean):Boolean {
        if(n<20 || b[0].toInt() ushr 4 != 4)return true
        fun byte(i:Int)=b[i].toInt() and 255
        fun word(i:Int)=byte(i)*256+byte(i+1)
        fun addr(i:Int)=(word(i) shl 16) or word(i+2)
        val h=(byte(0) and 15)*4; val proto=byte(9)
        if(h<20 || h+4>n || (proto != 6 && proto != 17) || word(6) and 0x1fff != 0)return true
        val key=if(out) Key(addr(12),word(h),addr(16),word(h+2),proto) else Key(addr(16),word(h+2),addr(12),word(h),proto)
        synchronized(this) {
            val now=SystemClock.elapsedRealtime()
            blocked[key]?.let { if(now-it<120000)return false else blocked.remove(key) }
            if(blocked.size>2048)blocked.entries.removeAll { now-it.value>=120000 }
            val flow=flows[key] ?: run {
                if(flows.size>=2048) flows.entries.iterator().also { it.next(); it.remove() }
                val uid=if(Build.VERSION.SDK_INT>=29) runCatching { cm.getConnectionOwnerUid(proto,
                    InetSocketAddress(ip(key.local),key.port),InetSocketAddress(ip(key.remote),key.remotePort)) }.getOrDefault(-1) else -1
                Flow(key,if(uid>=0)appName(uid) else "",0,0,now).also { flows[key]=it }
            }
            if(out)flow.up+=n else flow.down+=n
            flow.last=now
            if(proto==6 && h+14<=n && byte(h+13) and 5 != 0)flows.remove(key)
        }
        return true
    }
    companion object {
        @Volatile var current: ConnectionMonitor? = null
        fun ip(v:Int)=listOf(24,16,8,0).joinToString("."){ ((v ushr it) and 255).toString() }
    }
}
