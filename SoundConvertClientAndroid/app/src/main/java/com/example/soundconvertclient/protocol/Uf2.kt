package com.example.soundconvertclient.protocol

import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.MessageDigest

data class Uf2(val bytes: ByteArray, val sha256: String, val payloadBytes: Int) {
    companion object {
        const val MAX_BYTES=8*1024*1024
        fun parse(source: ByteArray): Uf2 {
            require(source.size in 512..MAX_BYTES && source.size%512==0) { "UF2 长度无效" }
            val data=source.copyOf(); val numbers=hashSetOf<Long>(); val addresses=hashSetOf<Long>(); var count=-1L
            for(o in data.indices step 512) {
                fun u(at: Int)=ByteBuffer.wrap(data,o+at,4).order(ByteOrder.LITTLE_ENDIAN).int.toLong() and 0xffffffffL
                require(u(0)==0x0a324655L && u(4)==0x9e5d5157L && u(508)==0x0ab16f30L) { "UF2 块损坏" }
                val flags=u(8); val address=u(12); val size=u(16); val n=u(20); val total=u(24); val family=u(28)
                if(o==0 && family==0xe48bff57L && flags==0xa000L && address==0x10ffff00L && size==256L && n==0L && total==2L && (32..287).all { data[o+it]==0xef.toByte() } && u(288)==0x9957e304L && (292..507).all { data[o+it]==0.toByte() }) continue
                require(family==0xe48bff59L && flags==0x2000L) { "仅支持 RP2350 Arm-S Flash UF2" }
                require(size==256L && address%256==0L && address>=0x10000000 && address+size<=0x101fe000) { "镜像可能覆盖配置区或超出 Flash" }
                require(total>0 && total<=data.size/512 && n<total && numbers.add(n) && addresses.add(address) && address==0x10000000+n*256) { "UF2 编号或地址无效" }
                if(count<0) count=total; require(count==total)
            }
            require(count>0 && numbers.size.toLong()==count && addresses.contains(0x10000000L)) { "UF2 镜像不完整" }
            return Uf2(data,MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) },numbers.size*256)
        }
    }
}
