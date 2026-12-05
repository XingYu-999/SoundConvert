package com.example.soundconvertclient

import com.example.soundconvertclient.protocol.*
import org.junit.Assert.*
import org.junit.Test
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread

class SessionPolicyTest {
    private val device="0123456789abcdef0123456789abcdef"
    private val transaction="1123456789abcdef0123456789abcdef"
    private fun rejects(action: ()->Unit) { try { action();fail("应拒绝无效配置") } catch(_: IllegalArgumentException) { } catch(_: IllegalStateException) { } }

    @Test fun usbNamesMatchFirmwareUtf16AndControlRules() {
        ConfigValidation.usbName("声卡".repeat(31)+"A")
        ConfigValidation.usbName("😀".repeat(31)+"A")
        listOf("", " name", "name ", "A".repeat(64), "😀".repeat(32), "A\u0085B", "A\u0000B", "\ud800").forEach { name -> rejects { ConfigValidation.usbName(name) } }
    }

    @Test fun staticAddressValidationRejectsWrongSubnetAndReservedHosts() {
        val good=mapOf("mode" to "static","ip" to "192.168.8.20","prefix_length" to 24,"gateway" to "192.168.8.1","dns" to "8.8.8.8")
        ConfigValidation.network(good)
        ConfigValidation.network(good+mapOf("gateway" to "0.0.0.0","dns" to "0.0.0.0"))
        listOf("192.168.8.0","192.168.8.255","127.0.0.1","224.1.1.1","169.254.8.2").forEach { ip -> rejects { ConfigValidation.network(good+("ip" to ip)) } }
        rejects { ConfigValidation.network(good+("gateway" to "192.168.9.1")) }
        rejects { ConfigValidation.network(good+("mask" to "255.0.255.0")) }
        rejects { ConfigValidation.network(good+("prefix_length" to 31)) }
        ConfigValidation.network(mapOf("mode" to "dhcp"))
    }

    @Test fun capabilitiesAndPortConflictsAreCheckedBeforeDeviceMutation() {
        val caps=mapOf("usb_device_profiles" to listOf("headphones"),"indicator_modes" to listOf("auto"))
        ConfigValidation.usb(mapOf("product_name" to "声卡","device_profile" to "headphones","formats_mask" to 1023,"capture_formats_mask" to 511),caps)
        rejects { ConfigValidation.usb(mapOf("device_profile" to "speaker"),caps) }
        rejects { ConfigValidation.usb(mapOf("formats_mask" to 1024),caps) }
        rejects { ConfigValidation.usb(mapOf("capture_formats_mask" to 0),caps) }
        rejects { ConfigValidation.ports(listOf(50001,50002,50001,50003)) }
        rejects { ConfigValidation.ports(listOf(50001,50002,50003,50002)) }
        rejects { ConfigValidation.ports(listOf(49160,0,0,0)) }
        ConfigValidation.ports(listOf(0,0,0,0))
    }

    @Test fun recoveryJournalRoundTripsAndRejectsDifferentBootOrDevice() {
        val record=TransactionRecord(transaction,device,"18446744073709551615","12","network","192.168.8.20","192.168.8.30","192.168.8.2","APPLYING","",1234,30)
        assertEquals(record,TransactionRecord.decode(record.encode()))
        record.verifyIdentity(device,"18446744073709551615")
        rejects { record.verifyIdentity(device,"1") }
        rejects { record.verifyIdentity(transaction,record.boot) }
    }

    private fun response(kind: Int,id: Long,sequence: Long,body: Obj)=Wire.control(id,sequence,123,body).also { it[5]=kind.toByte() }
    private fun hello(socket: Socket) {
        val request=Wire.read(socket.getInputStream());assertEquals("HELLO",request.body.text("op"))
        socket.getOutputStream().write(response(2,1,0,mapOf("ok" to true,"data" to mapOf("boot_id" to "123","device_id" to device,"protocol" to 1,"connection_mode" to "open","owner" to true))))
    }

    @Test fun controlEventsDoNotConsumeResponseAndBoardRejectionDoesNotCloseSession() {
        ServerSocket(0).use { server ->
            val error=AtomicReference<Throwable?>()
            val done=CountDownLatch(1)
            thread(isDaemon=true) { try { server.accept().use { socket ->
                hello(socket)
                val first=Wire.read(socket.getInputStream())
                socket.getOutputStream().write(response(3,0,1,mapOf("event" to "STATS","data" to emptyMap<String,Any>())))
                socket.getOutputStream().write(response(2,first.id,2,mapOf("ok" to false,"code" to "BUSY_OWNER","message" to "Read only")))
                val next=Wire.read(socket.getInputStream())
                socket.getOutputStream().write(response(2,next.id,3,mapOf("ok" to true,"data" to mapOf("status" to "ready"))))
            } } catch(e: Throwable) { error.set(e) } finally { done.countDown() } }
            ControlClient("127.0.0.1",server.localPort,null,device).use { client ->
                try { client.request("USB_HOST_KEY");fail() } catch(e: BoardError) { assertEquals("BUSY_OWNER",e.code) }
                assertFalse(client.closed)
                assertEquals("ready",client.request("GET_INFO").text("status"))
            }
            assertTrue(done.await(5,TimeUnit.SECONDS));error.get()?.let { throw AssertionError(it) }
        }
    }

    @Test fun cancellationCanCloseClientBeforeBlockingHandshake() {
        ServerSocket(0).use { server ->
            rejects { ControlClient("127.0.0.1",server.localPort,null,device) { it.close() } }
            server.soTimeout=100
            try { server.accept().close();fail("取消后不应连接 socket") } catch(_: java.net.SocketTimeoutException) { }
        }
    }

    private fun discoveryReply(request: Long,stage: Int=2): ByteArray {
        val fields=linkedMapOf(3 to byteArrayOf(192.toByte(),168.toByte(),8,30),7 to byteArrayOf(0xc0.toByte(),9),
            8 to ByteArray(8).also { Wire.put64(it,0,123) },9 to ByteArray(8).also { Wire.put64(it,0,12) },11 to byteArrayOf(0,0),12 to "INFO".toByteArray(),15 to byteArrayOf(stage.toByte()),0x8011 to ByteArray(16) { transaction.substring(it*2,it*2+2).toInt(16).toByte() })
        return ByteArray(56+fields.values.sumOf { 4+it.size }).also { b ->
            "UABD".toByteArray().copyInto(b);b[4]=1;b[5]=2;Wire.put16(b,6,56);Wire.put16(b,8,b.size);Wire.put16(b,10,1);Wire.put64(b,12,request)
            ByteArray(16) { device.substring(it*2,it*2+2).toInt(16).toByte() }.copyInto(b,20)
            var offset=56;fields.forEach { (type,value) -> Wire.put16(b,offset,type);Wire.put16(b,offset+2,value.size);value.copyInto(b,offset+4);offset+=4+value.size }
        }
    }

    @Test fun broadcastRecoveryRequiresStableIdentityAndMandatoryFields() {
        val reply=discoveryReply(99)
        val info=RecoveryWire.parse(reply,99,device,2)
        assertEquals("APPLIED",info.stage);assertEquals(transaction,info.transaction);assertEquals("192.168.8.30",info.address)
        rejects { RecoveryWire.parse(reply,98,device,2) }
        rejects { RecoveryWire.parse(reply,99,transaction,2) }
        rejects { RecoveryWire.parse(discoveryReply(99,99),99,device,2) }
        val request=RecoveryWire.request(100,device,52000,info,6,transaction)
        assertEquals(6,request[5].toInt());assertEquals(16,Wire.u16(request,56));assertEquals(0x8010,Wire.u16(request,62));assertEquals(0x8011,Wire.u16(request,74));assertEquals(0x8017,Wire.u16(request,94))
        rejects { RecoveryWire.request(100,device,52000,info,5,"wrong") }
    }
}
