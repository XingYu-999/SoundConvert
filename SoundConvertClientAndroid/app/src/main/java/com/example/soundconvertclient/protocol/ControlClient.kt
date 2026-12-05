package com.example.soundconvertclient.protocol

import android.net.Network
import java.io.Closeable
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

class BoardError(val code: String, message: String): Exception("$code · $message")

/** One reader owns framing; writes and requests are serialized; events never consume a response. */
class ControlClient(
    val address: String,
    port: Int,
    network: Network?,
    expectedId: String? = null,
    onOpening: (ControlClient)->Unit = {}
): Closeable {
    private val socket = Socket()
    private val pending = ConcurrentHashMap<Long, CompletableFuture<Wire.Frame>>()
    private var nextId=1L
    private var tx=0L
    private var rx=0L
    @Volatile var closed=false; private set
    var boot=0L; private set
    var deviceId=""; private set
    var owner=false; private set
    @Volatile var onEvent: ((Obj)->Unit)?=null
    init {
        try {
            // Publish the socket owner before connect/HELLO so cancellation can close a
            // blocking constructor, rather than leave an unowned connection behind.
            onOpening(this)
            check(!closed) { "连接已取消" }
            network?.bindSocket(socket); socket.tcpNoDelay=true; socket.connect(InetSocketAddress(address,port),5000); socket.soTimeout=5000
            socket.getOutputStream().write(Wire.control(1,0,0,mapOf("op" to "HELLO", "args" to mapOf("protocol_min" to 1,"protocol_max" to 1,"client_id" to "SoundConvertAndroid","connection_mode" to "open"))))
            val f=Wire.read(socket.getInputStream()); require(f.kind==2 && f.id==1L && f.seq==0L) { "HELLO 响应不匹配" }
            val data=checked(f.body); boot=data.text("boot_id").toULong().toLong(); deviceId=data.text("device_id")
            require(boot!=0L && f.boot==boot && data.number("protocol")==1 && data.text("connection_mode")=="open" && deviceId.matches(Regex("[0-9a-f]{32}"))) { "设备身份不合法" }
            require(expectedId==null || expectedId==deviceId) { "IP 地址上的设备身份已改变，连接已取消" }
            owner=data.flag("owner"); nextId=2; socket.soTimeout=0
            thread(name="uab-control-reader",isDaemon=true) {
                try { while(!closed) {
                    val frame=Wire.read(socket.getInputStream()); require(frame.boot==boot && java.lang.Long.compareUnsigned(frame.seq,rx)>0) { "陈旧控制帧" }; rx=frame.seq
                    if(frame.kind==3 && frame.id==0L) runCatching { onEvent?.invoke(frame.body) }
                    else { require(frame.kind==2 && frame.id!=0L); val waiter=pending.remove(frame.id) ?: error("未知响应 ID"); waiter.complete(frame) }
                } } catch(e: Exception) { pending.values.forEach { it.completeExceptionally(e) }; close() }
            }
        } catch(e: Exception) { close(); throw e }
    }
    @Synchronized fun request(op: String, args: Obj=emptyMap(), revision: String?=null): Obj {
        check(!closed) { "控制连接已断开" }
        check(nextId<=0xffffffffL && tx!=-1L) { "控制序号已耗尽，请重新连接" }
        val id=nextId++; val future=CompletableFuture<Wire.Frame>(); pending[id]=future
        val body=linkedMapOf<String,Any?>("op" to op,"args" to args); if(revision!=null) body["expected_revision"]=revision
        try { socket.getOutputStream().write(Wire.control(id,++tx,boot,body)); return checked(future.get(3,TimeUnit.SECONDS).body) }
        catch(e: BoardError) { throw e }
        catch(e: Exception) { close(); throw e }
        finally { pending.remove(id) }
    }
    private fun checked(body: Obj): Obj { if(!body.flag("ok")) throw BoardError(body.text("code"),body.text("message")); return body.obj("data") }
    override fun close() { closed=true; runCatching { socket.close() }; pending.values.forEach { it.completeExceptionally(IllegalStateException("控制连接已关闭")) }; pending.clear() }
}
