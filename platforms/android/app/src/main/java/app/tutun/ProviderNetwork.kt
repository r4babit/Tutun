package app.tutun

/** Apply provider defaults only where the user has left the feature off. */
internal fun Settings.withProviderNetwork(sub: Subscription?): Settings {
    val h = sub?.providerOptions ?: return this
    fun flag(key: String) = h[key]?.trim()?.lowercase() in setOf("1","true","yes","on")
    val range = Regex("[0-9]{1,5}(-[0-9]{1,5})?")
    fun numeric(key: String, fallback: String) = h[key]?.trim()?.takeIf(range::matches) ?: fallback
    var result = this
    if (!fragment && flag("fragmentation-enable")) {
        val packets = h["fragmentation-packets"]?.trim()?.lowercase() ?: "tlshello"
        if (packets in setOf("all","tlshello") || range.matches(packets))
            result = result.copy(fragment = true, fragmentPackets = packets,
                fragmentLength = numeric("fragmentation-length","100-200"), fragmentInterval = numeric("fragmentation-interval","10-20"))
    }
    if (!noise && flag("noises-enable")) {
        val type = h["noises-type"]?.trim()?.lowercase() ?: "rand"
        val packet = h["noises-packet"]?.trim() ?: "10-20"
        val valid = when(type) {
            "rand" -> range.matches(packet)
            "hex" -> packet.length in 2..512 && packet.length % 2 == 0 && packet.all { it.digitToIntOrNull(16) != null }
            "str" -> packet.length in 1..256
            else -> false
        }
        if (valid) result = result.copy(noise = true, noiseType = type, noisePacket = packet, noiseDelay = numeric("noises-delay","10-16"))
    }
    return result
}

data class ProviderDns(val url: java.net.URI, val ip: String) {
    companion object {
        fun from(subscription: Subscription?): ProviderDns? {
            val h = subscription?.providerOptions ?: return null
            if (h["server-address-resolve-enable"]?.lowercase() !in setOf("1","true","on","yes")) return null
            val url = runCatching { java.net.URI(h["server-address-resolve-dns-domain"]?.trim() ?: return null) }.getOrNull() ?: return null
            if (!url.scheme.equals("https", true) || url.host.isNullOrBlank() || url.userInfo != null || url.fragment != null) return null
            val ip = h["server-address-resolve-dns-ip"]?.trim() ?: return null
            return if (AddressPolicy.isIpLiteral(ip)) ProviderDns(url, ip) else null
        }
    }
}
