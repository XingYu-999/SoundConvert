package com.example.soundconvertclient.protocol

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.nio.charset.CodingErrorAction
import java.security.SecureRandom

/** Existing UABD v1 maintenance path; no new firmware messages are introduced. */
object RecoveryWire {
    data class Info(val device: String, val boot: Long, val revision: Long, val nonce: ByteArray,
        val transaction: String, val stage: String, val address: String, val port: Int,
        val code: Int, val reason: String)

    fun request(id: Long, device: String, replyPort: Int, challenge: Info?=null, operation: Int=1, transaction: String=""): ByteArray {
        require(device.matches(Regex("[0-9a-f]{32}")) && replyPort in 1024..65535)
        require(operation in listOf(1,5,6)) { "恢复路径仅支持查询、确认与回滚" }
        val fields=linkedMapOf<Int,ByteArray>(16 to ByteArray(2).also { Wire.put16(it,0,replyPort) })
        if(operation!=1) {
            require(challenge!=null && challenge.device==device && transaction.matches(Regex("[0-9a-f]{32}")))
            fields[0x8010]=ByteArray(8).also { Wire.put64(it,0,challenge.revision) }
            fields[0x8011]=hex(transaction)
            fields[0x8017]=ByteArray(8).also { Wire.put64(it,0,challenge.boot) }
        }
        return ByteArray(56+fields.values.sumOf { 4+it.size }).also { b ->
            "UABD".toByteArray().copyInto(b);b[4]=1;b[5]=operation.toByte();Wire.put16(b,6,56);Wire.put16(b,8,b.size);Wire.put64(b,12,id)
            hex(device).copyInto(b,20)
            (challenge?.nonce ?: ByteArray(16).also { SecureRandom().nextBytes(it) }).copyInto(b,36)
            var offset=56
            fields.forEach { (type,value) -> Wire.put16(b,offset,type);Wire.put16(b,offset+2,value.size);value.copyInto(b,offset+4);offset+=4+value.size }
        }
    }

    fun parse(bytes: ByteArray, request: Long, device: String, responseKind: Int): Info {
        require(bytes.size in 56..1024 && Wire.magic(bytes,"UABD") && bytes[4].toInt()==1 && bytes[5].toInt()==responseKind)
        require(Wire.u16(bytes,6)==56 && Wire.u16(bytes,8)==bytes.size && Wire.u16(bytes,10)==1 && Wire.u64(bytes,12)==request && Wire.u16(bytes,52)==0 && Wire.u16(bytes,54)==0)
        val identity=bytes.copyOfRange(20,36).joinToString("") { "%02x".format(it) }
        require(identity==device) { "恢复回复不是原设备" }
        val fields=linkedMapOf<Int,ByteArray>();var offset=56;var previous=0
        while(offset<bytes.size) {
            require(offset+4<=bytes.size);val type=Wire.u16(bytes,offset);val length=Wire.u16(bytes,offset+2);offset+=4
            require(type>previous && offset+length<=bytes.size);previous=type
            require(type and 0x8000==0 || type==0x8011) { "未知必需恢复字段" }
            fields[type]=bytes.copyOfRange(offset,offset+length);offset+=length
        }
        fun field(type: Int, size: Int)=fields[type]?.also { require(it.size==size) } ?: error("缺少恢复字段 $type")
        fun text(type: Int): String { val value=fields[type] ?: return "";return Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(value)).toString() }
        val boot=Wire.u64(field(8,8),0);require(boot!=0L)
        val tx=fields[0x8011]?.also { require(it.size==16) }?.joinToString("") { "%02x".format(it) } ?: ""
        val stage=when(field(15,1)[0].toInt()) { 0->"UNKNOWN";1->"PREPARED";2->"APPLIED";3->"COMMITTED";4->"ROLLED_BACK";else->error("非法事务阶段") }
        val port=Wire.u16(field(7,2),0);require(port>0)
        return Info(identity,boot,Wire.u64(field(9,8),0),bytes.copyOfRange(36,52),tx,stage,
            field(3,4).joinToString(".") { (it.toInt() and 255).toString() },port,Wire.u16(field(11,2),0),text(12))
    }
    private fun hex(value: String)=ByteArray(value.length/2) { value.substring(it*2,it*2+2).toInt(16).toByte() }
}

class NetworkRecovery(private val bind: (DatagramSocket)->Unit, private val cancelled: ()->Boolean = { false }) {
    fun exchange(device: String, challenge: RecoveryWire.Info?=null, confirm: Boolean?=null, transaction: String=""): RecoveryWire.Info {
        val kind=when(confirm) { null->1;true->5;false->6 }
        DatagramSocket(null).use { socket ->
            bind(socket);socket.bind(InetSocketAddress(0));socket.broadcast=true;socket.soTimeout=150
            val id=SecureRandom().nextLong()
            // Retries preserve both ID and payload, as required by firmware's replay cache.
            val request=RecoveryWire.request(id,device,socket.localPort,challenge,kind,transaction)
            val deadline=System.nanoTime()+2_500_000_000L;var nextSend=0L;var sends=0
            val bytes=ByteArray(1025);val packet=DatagramPacket(bytes,bytes.size)
            while(System.nanoTime()<deadline) {
                check(!cancelled()) { "广播恢复已取消" }
                if(sends<3 && System.nanoTime()>=nextSend) { socket.send(DatagramPacket(request,request.size,InetAddress.getByName("255.255.255.255"),49160));sends++;nextSend=System.nanoTime()+500_000_000L }
                try {
                    packet.length=bytes.size;socket.receive(packet)
                    val result=try { RecoveryWire.parse(bytes.copyOf(packet.length),id,device,if(kind==1) 2 else 7) } catch(_: Exception) { continue }
                    if(result.code!=0) throw BoardError(result.reason,"UDP 恢复操作未被板端接受")
                    return result
                } catch(_: SocketTimeoutException) { }
            }
            error("UDP 恢复未应答；广播可能被隔离。保持恢复日志，稍后重新查询。")
        }
    }
}
