package com.example.soundconvertclient.protocol

/** Local checks mirror uab_network.c/usb_descriptors.c; board validation remains authoritative. */
object ConfigValidation {
    fun usb(candidate: Obj, capabilities: Obj) {
        require(candidate.isNotEmpty()) { "USB 配置不能为空" }
        candidate.forEach { (key, value) -> when(key) {
            "product_name", "manufacturer_name", "playback_name" -> usbName(value as? String ?: error("USB 名称须为文本"))
            "device_profile" -> require(value is String && value in (capabilities["usb_device_profiles"] as? List<*> ?: emptyList<Any>())) { "固件未声明此 USB 设备类型" }
            "indicator_mode" -> require(value is String && value in (capabilities["indicator_modes"] as? List<*> ?: emptyList<Any>())) { "固件未声明此指示灯模式" }
            "formats_mask" -> mask(value, 0x3ff, "播放格式")
            "capture_formats_mask" -> mask(value, 0x1ff, "输入格式")
            "hid_consumer_compat", "hi_res_enabled" -> require(value is Boolean) { "$key 须为布尔值" }
            else -> error("未知 USB 配置字段：$key")
        } }
    }

    fun usbName(value: String) {
        require(value.isNotEmpty() && value.length<=63 && value.first()!=' ' && value.last()!=' ') { "USB 名称须为 1–63 个 UTF-16 单元，首尾不能为空格" }
        var index=0
        while(index<value.length) {
            val c=value[index++]
            require(c.code !in 0..31 && c.code !in 0x7f..0x9f) { "USB 名称不能含控制字符" }
            if(c.isHighSurrogate()) require(index<value.length && value[index++].isLowSurrogate()) { "USB 名称含非法字符" }
            else require(!c.isLowSurrogate()) { "USB 名称含非法字符" }
        }
        require(value.toByteArray(Charsets.UTF_8).size<=252) { "USB 名称编码过长" }
    }

    private fun mask(value: Any?, maximum: Int, label: String) {
        val bits=value?.toString()?.toIntOrNull() ?: error("$label 掩码须为整数")
        require(bits>0 && bits and maximum.inv()==0) { "$label 掩码无效" }
    }

    fun network(candidate: Obj, committed: Obj = emptyMap()) {
        require(candidate.isNotEmpty() && candidate.keys.all { it in setOf("mode","ip","mask","prefix_length","gateway","dns") }) { "网络配置字段无效" }
        val merged=committed+candidate
        val mode=merged.text("mode")
        require(mode in listOf("dhcp","static")) { "请选择 DHCP 或静态 IPv4" }
        if(mode=="dhcp") return
        val ip=address(merged.text("ip"), "IPv4 地址")
        val prefix=if(candidate.containsKey("prefix_length")) candidate.text("prefix_length").toIntOrNull() else merged.text("prefix_length").toIntOrNull()
        val mask=if(candidate.containsKey("mask")) address(candidate.text("mask"),"子网掩码") else if(prefix!=null && prefix in 1..30) (0xffffffffL shl (32-prefix)) and 0xffffffffL else error("前缀长度须为 1–30")
        val inverse=mask xor 0xffffffffL
        require(mask!=0L && inverse>=3 && (inverse and (inverse+1))==0L) { "子网掩码须连续，前缀长度须为 1–30" }
        require(usable(ip) && (ip and inverse)!=0L && (ip and inverse)!=inverse) { "IPv4 须为可用主机地址，不能是网络号、广播、回环或链路本地地址" }
        val gateway=address(merged.text("gateway","0.0.0.0"),"网关")
        require(gateway==0L || usable(gateway) && (gateway and mask)==(ip and mask) && (gateway and inverse)!=0L && (gateway and inverse)!=inverse) { "网关须为同子网中的可用地址，或 0.0.0.0" }
        val dns=address(merged.text("dns","0.0.0.0"),"DNS")
        require(dns==0L || usable(dns)) { "DNS 地址无效" }
    }

    private fun address(text: String, label: String): Long {
        require(Wire.ipv4(text)) { "$label 须为 IPv4 地址" }
        return text.split('.').fold(0L) { n, part -> (n shl 8) or part.toLong() }
    }
    private fun usable(address: Long): Boolean {
        val first=address ushr 24
        return first!=0L && first!=127L && first<224L && (address ushr 16)!=0xa9feL
    }

    fun ports(values: List<Int>) {
        require(values.size==4 && values.all { it==0 || it in 1024..65535 }) { "端口须为自动或 1024–65535" }
        require(values[0]==0 || values[0]!=values[2]) { "板端两路音频端口不能相同" }
        require(values[1]==0 || values[1]!=values[3]) { "手机两路音频端口不能相同" }
        require(values[0] !in listOf(49160,49161) && values[2] !in listOf(49160,49161)) { "板端音频端口不能使用 49160 / 49161" }
    }
}

/** A recovery record contains identities, never a live token or automatic capture intent. */
data class TransactionRecord(
    val id: String, val device: String, val boot: String, val revision: String,
    val kind: String, val originalAddress: String, val candidateAddress: String,
    val localAddress: String, val phase: String, val usbRevision: String,
    val recordedAtMillis: Long, val timeoutSeconds: Int
) {
    fun encode(): String=Json.encode(mapOf("id" to id,"device" to device,"boot" to boot,"revision" to revision,
        "kind" to kind,"original_address" to originalAddress,"candidate_address" to candidateAddress,
        "local_address" to localAddress,"phase" to phase,"usb_revision" to usbRevision,
        "recorded_at_ms" to recordedAtMillis.toString(),"timeout_seconds" to timeoutSeconds))

    fun verifyIdentity(deviceId: String, bootId: String) {
        require(device==deviceId) { "必须查询原事务设备" }
        require(boot.isBlank() || boot==bootId) { "开发板已重启，原事务结果不可确认；请读取当前配置并重新核对" }
    }

    companion object {
        fun decode(encoded: String): TransactionRecord {
            val obj=Json.parse(encoded.toByteArray(Charsets.UTF_8))
            val result=TransactionRecord(obj.text("id"),obj.text("device"),obj.text("boot"),obj.text("revision"),
                obj.text("kind"),obj.text("original_address"),obj.text("candidate_address"),obj.text("local_address"),
                obj.text("phase"),obj.text("usb_revision"),obj.text("recorded_at_ms").toLong(),obj.number("timeout_seconds"))
            require(result.id.matches(Regex("[0-9a-f]{32}")) && result.device.matches(Regex("[0-9a-f]{32}"))) { "事务恢复日志身份无效" }
            return result
        }
    }
}
