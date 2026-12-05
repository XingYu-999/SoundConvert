package com.example.soundconvertclient.protocol

import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.charset.CodingErrorAction
import java.security.SecureRandom

typealias Obj = Map<String, Any?>
fun Obj.obj(key: String): Obj = (this[key] as? Map<*, *>)?.entries?.associate { it.key.toString() to it.value } ?: emptyMap()
fun Obj.text(key: String, default: String = ""): String = this[key]?.toString() ?: default
fun Obj.number(key: String, default: Int = 0): Int = this[key]?.toString()?.toIntOrNull() ?: default
fun Obj.flag(key: String): Boolean = this[key] == true

/** A bounded strict JSON reader: duplicate keys are detected before materializing a map. */
object Json {
    data class Number(val raw: String) { override fun toString() = raw }
    fun parse(bytes: ByteArray): Obj {
        require(bytes.size <= 8192) { "JSON 超过 8192 字节" }
        val text = Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT)
            .onUnmappableCharacter(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(bytes)).toString()
        return Reader(text).root()
    }
    fun encode(value: Any?): String = when(value) {
        null -> "null"
        is String -> buildString { append('"'); value.forEach { c -> append(when(c) {
            '"' -> "\\\""; '\\' -> "\\\\"; '\n' -> "\\n"; '\r' -> "\\r"; '\t' -> "\\t"
            else -> if(c.code < 32) "\\u%04x".format(c.code) else c.toString()
        }) }; append('"') }
        is Map<*, *> -> value.entries.joinToString(",", "{", "}") { encode(it.key.toString()) + ":" + encode(it.value) }
        is Iterable<*> -> value.joinToString(",", "[", "]") { encode(it) }
        is Boolean, is Int, is Long, is Float, is Double, is Number -> value.toString()
        else -> error("不支持 JSON 类型 ${value.javaClass}")
    }
    private class Reader(val s: String) {
        var i = 0
        fun ws() { while(i < s.length && s[i] in " \t\r\n") i++ }
        fun take(c: Char): Boolean { ws(); return if(i < s.length && s[i] == c) { i++; true } else false }
        fun expect(c: Char) { require(take(c)) { "JSON 语法错误 @$i" } }
        fun root(): Obj { ws(); require(i < s.length && s[i] == '{'); val v = value(0); ws(); require(i == s.length); @Suppress("UNCHECKED_CAST") return v as Obj }
        fun value(depth: Int): Any? {
            ws(); require(i < s.length); return when(s[i]) {
                '{' -> { require(depth < 16); i++; val map = linkedMapOf<String, Any?>(); if(!take('}')) {
                    do { ws(); val key = string(); require(!map.containsKey(key)) { "重复 JSON 字段 $key" }; expect(':'); map[key] = value(depth + 1) } while(take(',')); expect('}') }; map }
                '[' -> { require(depth < 16); i++; val a = mutableListOf<Any?>(); if(!take(']')) { do { a += value(depth+1) } while(take(',')); expect(']') }; a }
                '"' -> string()
                't' -> literal("true", true); 'f' -> literal("false", false); 'n' -> literal("null", null)
                else -> { val start = i; while(i < s.length && s[i] in "-+0123456789.eE") i++; val n = s.substring(start,i); require(n.matches(Regex("-?(0|[1-9][0-9]*)(\\.[0-9]+)?([eE][+-]?[0-9]+)?"))); Number(n) }
            }
        }
        fun literal(text: String, result: Any?): Any? { require(s.startsWith(text,i)); i += text.length; return result }
        fun string(): String {
            expect('"'); val b = StringBuilder(); var closed = false
            while(i < s.length) { var c = s[i++]; if(c == '"') { closed = true; break }
                if(c == '\\') { require(i < s.length); c = when(val e = s[i++]) {
                    '"','\\','/' -> e; 'b' -> '\b'; 'f' -> '\u000c'; 'n' -> '\n'; 'r' -> '\r'; 't' -> '\t'
                    'u' -> { require(i + 4 <= s.length); s.substring(i,i+4).toInt(16).toChar().also { i += 4 } }; else -> error("非法 JSON 转义")
                } } else require(c.code >= 32)
                require(c != '\u0000'); b.append(c)
            }; require(closed)
            val result = b.toString(); var j=0
            while(j < result.length) { val c=result[j++]; if(c.isHighSurrogate()) { require(j < result.length && result[j++].isLowSurrogate()) } else require(!c.isLowSurrogate()) }
            return result
        }
    }
}

object Wire {
    fun u16(b: ByteArray, o: Int) = ((b[o].toInt() and 255) shl 8) or (b[o+1].toInt() and 255)
    fun u32(b: ByteArray, o: Int) = ByteBuffer.wrap(b,o,4).int.toLong() and 0xffffffffL
    fun u64(b: ByteArray, o: Int) = ByteBuffer.wrap(b,o,8).long
    fun put16(b: ByteArray, o: Int, n: Int) { ByteBuffer.wrap(b,o,2).putShort(n.toShort()) }
    fun put32(b: ByteArray, o: Int, n: Long) { ByteBuffer.wrap(b,o,4).putInt(n.toInt()) }
    fun put64(b: ByteArray, o: Int, n: Long) { ByteBuffer.wrap(b,o,8).putLong(n) }
    fun magic(b: ByteArray, value: String) = b.size >= 4 && value.length==4 && (0..3).all { b[it].toInt()==value[it].code }
    data class Frame(val kind: Int, val id: Long, val seq: Long, val boot: Long, val body: Obj)
    fun control(id: Long, seq: Long, boot: Long, body: Obj): ByteArray {
        val p = Json.encode(body).toByteArray(); Json.parse(p)
        return ByteArray(32+p.size).also { b -> "UABC".toByteArray().copyInto(b); b[4]=1; b[5]=1; put32(b,8,p.size.toLong()); put32(b,12,id); put64(b,16,seq); put64(b,24,boot); p.copyInto(b,32) }
    }
    fun read(input: InputStream): Frame {
        fun exact(n: Int): ByteArray { val b=ByteArray(n); var p=0; while(p<n) { val count=input.read(b,p,n-p); check(count>0) { "控制连接已关闭" }; p+=count }; return b }
        val h=exact(32); require(magic(h,"UABC") && h[4].toInt()==1 && h[5].toInt() in 1..3 && u16(h,6)==0 && u32(h,8)<=8192) { "非法控制帧" }
        return Frame(h[5].toInt(),u32(h,12),u64(h,16),u64(h,24),Json.parse(exact(u32(h,8).toInt())))
    }
    fun discover(id: Long, port: Int): ByteArray = ByteArray(62).also { b ->
        require(port in 1024..65535); "UABD".toByteArray().copyInto(b); b[4]=1; b[5]=1; put16(b,6,56); put16(b,8,b.size); put64(b,12,id)
        val nonce=ByteArray(16); SecureRandom().nextBytes(nonce); nonce.copyInto(b,36)
        put16(b,56,16); put16(b,58,2); put16(b,60,port)
    }
    data class Device(val id: String, val name: String, val firmware: String, val ip: String, val port: Int)
    fun discovery(b: ByteArray, id: Long): Device {
        require(b.size in 56..1024 && magic(b,"UABD") && b[4].toInt()==1 && b[5].toInt()==2 && u16(b,6)==56 && u16(b,8)==b.size && u16(b,10)==1 && u64(b,12)==id && u16(b,52)==0 && u16(b,54)==0)
        val deviceId=b.copyOfRange(20,36).joinToString("") { "%02x".format(it) }; require(deviceId.any { it!='0' })
        var name="开发板"; var firmware=""; var ip="0.0.0.0"; var port=49161; var pos=56; var last=0
        while(pos<b.size) { require(pos+4<=b.size); val t=u16(b,pos); val n=u16(b,pos+2); pos+=4; require(t>last && pos+n<=b.size); last=t
            when(t) {
                1,2 -> { require(n<=64); val text=Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(b,pos,n)).toString(); if(t==1) name=text else firmware=text }
                3 -> { require(n==4); ip=(pos until pos+4).joinToString(".") { (b[it].toInt() and 255).toString() } }
                7 -> { require(n==2); port=u16(b,pos); require(port>0) }
                0x8011 -> require(n==16)
                else -> require(t and 0x8000==0) { "未知关键 TLV" }
            }; pos+=n
        }; return Device(deviceId,name,firmware,ip,port)
    }
    fun ipv4(s: String): Boolean { val a=s.split('.'); return a.size==4 && a.all { it.isNotEmpty() && it.length<=3 && it.all(Char::isDigit) && (it.toIntOrNull() ?: -1) in 0..255 } }
}
