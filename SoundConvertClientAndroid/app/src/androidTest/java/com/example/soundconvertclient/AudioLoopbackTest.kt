package com.example.soundconvertclient

import androidx.test.ext.junit.runners.AndroidJUnit4
import com.example.soundconvertclient.audio.Playback
import com.example.soundconvertclient.protocol.ControlClient
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.json.JSONObject
import java.io.Closeable
import java.io.DataInputStream
import java.net.*
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import java.util.concurrent.locks.LockSupport
import kotlin.concurrent.thread

/** Independent test peer on the phone. This verifies Android AudioTrack, not real-board audio. */
@RunWith(AndroidJUnit4::class)
class AudioLoopbackTest {
    @Test fun fragmentedControlEventsAndRealAudioTrackPlayback() {
        Peer().use { peer ->
            ControlClient("127.0.0.1",peer.port,null).use { c ->
                val event=AtomicBoolean();c.onEvent={ event.set(true) }
                c.request("GET_INFO");assertTrue(event.get());assertTrue(c.owner)
                val error=AtomicReference<Exception?>();val status=AtomicReference("")
                val player=Playback(c,null,40,{ status.set(it) },{ error.set(it) })
                try {
                    player.start(c.request("GET_INFO"));val deadline=System.nanoTime()+5_000_000_000
                    while(player.packets<200 && error.get()==null && System.nanoTime()<deadline) { Thread.sleep(20) }
                    assertNull(error.get());assertTrue("应收到有效 PCM 包",player.packets>=200)
                    val outputDeadline=System.nanoTime()+3_000_000_000
                    while(status.get()!="监听中" && System.nanoTime()<outputDeadline) Thread.sleep(20)
                    assertEquals("监听中",status.get());assertTrue(player.bufferMs<=40);assertTrue("错误 token 包应拒绝",player.invalid>=1)
                    player.keepalive();player.close();player.stopRemote();assertTrue(peer.stopped.get())
                } finally { player.close() }
            }
        }
    }
    private class Peer: Closeable {
        private val loopback=InetAddress.getByName("127.0.0.1")
        private val server=ServerSocket(0,1,loopback)
        private val udp=DatagramSocket(0,loopback)
        private val active=AtomicBoolean(true)
        private var client: Socket?=null
        @Volatile private var remote: InetSocketAddress?=null
        @Volatile private var running=false
        val stopped=AtomicBoolean()
        val port get()=server.localPort
        private val format="{\"sample_rate\":48000,\"bits\":16,\"channels\":2,\"sample_format\":\"S16LE\"}"
        private val info="{\"model\":\"Test peer\",\"usb_emulation\":{\"state\":\"RUNNING\",\"revision\":\"1\"},\"usb\":{\"format\":$format}}"
        init {
            thread(name="test-peer-tcp",isDaemon=true) { runCatching {
                server.accept().use { socket -> client=socket;val input=DataInputStream(socket.getInputStream());val out=socket.getOutputStream();var seq=0L
                    fun send(kind: Int,id: Int,sequence: Long,data: String) {
                        val payload=data.toByteArray();val bytes=ByteBuffer.allocate(32+payload.size).put("UABC".toByteArray()).put(1).put(kind.toByte()).putShort(0).putInt(payload.size).putInt(id).putLong(sequence).putLong(1).put(payload).array()
                        var p=0;while(p<bytes.size) { val n=minOf(3,bytes.size-p);out.write(bytes,p,n);p+=n };out.flush()
                    }
                    while(active.get()) { val header=ByteArray(32);input.readFully(header);val h=ByteBuffer.wrap(header);h.position(8);val length=h.int;val id=h.int;val payload=ByteArray(length);input.readFully(payload);val request=JSONObject(String(payload));val op=request.getString("op");val args=request.getJSONObject("args")
                        val result=when(op) {
                            "HELLO" -> "{\"device_id\":\"00000000000000000000000000000001\",\"boot_id\":\"1\",\"protocol\":1,\"connection_mode\":\"open\",\"owner\":true}"
                            "STREAM_PREPARE" -> { remote=InetSocketAddress(loopback,args.getInt("receive_port"));"{\"stream_id\":1,\"epoch\":1,\"session_token\":\"2\",\"source_port\":${udp.localPort},\"format\":$format,\"follow_usb\":true,\"codec\":\"pcm\",\"fec_mode\":\"none\"}" }
                            "STREAM_START" -> { running=true;"{}" }
                            "STREAM_STOP" -> { running=false;stopped.set(true);"{}" }
                            else -> info
                        }
                        if(op=="GET_INFO") send(3,0,++seq,"{\"event\":\"stats\",\"data\":{}}")
                        send(2,id,if(op=="HELLO") 0 else ++seq,"{\"ok\":true,\"code\":\"OK\",\"data\":$result}")
                    }
                }
            } }
            thread(name="test-peer-probe",isDaemon=true) { runCatching { val b=ByteArray(1200);val p=DatagramPacket(b,b.size);while(active.get()) { p.length=b.size;udp.receive(p);udp.send(DatagramPacket(b,p.length,p.socketAddress)) } } }
            thread(name="test-peer-pcm",isDaemon=true) { var sequence=0;var index=0L;var deadline=System.nanoTime()
                val bytes=ByteBuffer.allocate(240).put("UABA".toByteArray()).put(1).put(48).putShort(2).putInt(1).putInt(1).putInt(0).putLong(0).putInt(48000).putShort(48).put(2).put(1).putShort(192).putShort(0).putLong(2).array()
                while(active.get()) { if(!running || remote==null) { Thread.sleep(2);deadline=System.nanoTime();continue }
                    ByteBuffer.wrap(bytes).putInt(16,sequence++).putLong(20,index);index+=48
                    if(sequence==3) ByteBuffer.wrap(bytes).putLong(40,999) else ByteBuffer.wrap(bytes).putLong(40,2)
                    runCatching { udp.send(DatagramPacket(bytes,bytes.size,remote)) };deadline+=1_000_000;val wait=deadline-System.nanoTime();if(wait>0) LockSupport.parkNanos(wait)
                }
            }
        }
        override fun close() { active.set(false);runCatching { client?.close() };server.close();udp.close() }
    }
}
