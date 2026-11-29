package app.tutun

internal object IPv4Routes {
    fun prefix(value: String): Pair<Long, Int> {
        val address = value.substringBefore('/')
        val bits = value.substringAfter('/', "32").toIntOrNull()
        require(AddressPolicy.isIpLiteral(address) && bits != null && bits in 0..32) { "Некорректная IPv4-сеть: $value" }
        val ip = address.split('.').fold(0L) { acc, n -> (acc shl 8) + n.toInt() }
        return (ip and (-1L shl (32 - bits))) to bits
    }

    fun included(exclusions: List<String>): List<Pair<String, Int>> {
        val ranges = exclusions.map(::prefix).map { (base, bits) -> base until base + (1L shl (32-bits)) }
        val result = mutableListOf<Pair<String,Int>>()
        fun visit(base: Long, bits: Int) {
            val width = 1L shl (32-bits)
            val end = base + width - 1
            if (ranges.any { base >= it.first && end <= it.last }) return
            if (ranges.any { it.first <= end && it.last >= base }) {
                visit(base, bits + 1)
                visit(base + width / 2, bits + 1)
            } else {
                val address = listOf(24,16,8,0).joinToString(".") { ((base shr it) and 255).toString() }
                result.add(address to bits)
            }
        }
        visit(0,0)
        require(result.isNotEmpty()) { "Исключения охватывают весь туннель" }
        return result
    }
}
