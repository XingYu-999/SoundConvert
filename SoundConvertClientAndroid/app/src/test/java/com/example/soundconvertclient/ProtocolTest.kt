package com.example.soundconvertclient

import com.example.soundconvertclient.protocol.*
import com.example.soundconvertclient.audio.*
import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayInputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

class ProtocolTest {
    private fun rejects(block: ()->Unit) { try { block();fail("应拒绝非法输入") } catch(e: IllegalArgumentException) {} catch(e: IllegalStateException) {} }
    @Test fun unsignedIdentityAndFragmentedControl() {
        val bytes=Wire.control(12,Long.MIN_VALUE,-1,mapOf("op" to "TEST","args" to mapOf("boot" to "18446744073709551615")))
        assertEquals("5541424301010000",bytes.take(8).joinToString("") { "%02x".format(it) })
        val input=object: ByteArrayInputStream(bytes) { override fun read(b: ByteArray,off: Int,len: Int)=super.read(b,off,minOf(1,len)) }
        val result=Wire.read(input);assertEquals(12L,result.id);assertEquals(Long.MIN_VALUE,result.seq);assertEquals(-1L,result.boot);assertEquals("18446744073709551615",result.body.obj("args").text("boot"))
    }
    @Test fun jsonRejectsDuplicateKeysUtf8AndDepth() {
        listOf("{\"a\":1,\"a\":2}","{\"a\":{\"x\":1,\"x\":2}}","{\"x\":\"\\u0000\"}","[]","{\"x\":01}","{\"x\":NaN}","{\"x\":\"\\ud800\"}","{\"a\":true} trailing","{".repeat(18)).forEach { rejects { Json.parse(it.toByteArray()) } }
        try { Json.parse(byteArrayOf(123,34,120,34,58,34,0xc0.toByte(),0x80.toByte(),34,125));fail() } catch(e: java.nio.charset.CharacterCodingException) {}
        var nested="1";repeat(17) { nested="{\"x\":$nested}" };rejects { Json.parse(nested.toByteArray()) }
        assertEquals("中\n文",Json.parse("{\"v\":\"中\\n文\"}".toByteArray()).text("v"))
        assertEquals("[1,true,\"x\"]",Json.encode(listOf(1,true,"x")))
    }
    @Test fun oversizedAndTruncatedControl() {
        val bytes=Wire.control(1,0,0,mapOf("x" to 1));Wire.put32(bytes,8,8193);rejects { Wire.read(ByteArrayInputStream(bytes)) }
        rejects { Wire.read(ByteArrayInputStream(byteArrayOf(1,2,3))) }
    }
    @Test fun discoveryHasReplyPortAndRejectsMismatches() {
        val b=Wire.discover(0x0102030405060708,52345);assertEquals(62,b.size);assertEquals(16,Wire.u16(b,56));assertEquals(52345,Wire.u16(b,60))
        rejects { Wire.discovery(b,0x0102030405060708) }
        val r=ByteArray(67);b.copyInto(r,0,0,56);r[5]=2;r[20]=1;Wire.put16(r,8,r.size);Wire.put16(r,10,1);Wire.put16(r,56,3);Wire.put16(r,58,4);byteArrayOf(192.toByte(),168.toByte(),0,22).copyInto(r,60);Wire.put16(r,64,7)
        rejects { Wire.discovery(r,0x0102030405060708) }
        val valid=r.copyOf(64);Wire.put16(valid,8,64);assertEquals("192.168.0.22",Wire.discovery(valid,0x0102030405060708).ip)
        rejects { Wire.discovery(valid,99) }
    }
    private val format=PcmFormat()
    private val descriptor=Descriptor(12,3,123,52000,format,true)
    private fun packet(index: Long=0,epoch: Long=3): ByteArray=ByteArray(48+48*4).also { b->AudioWire.probe(descriptor).copyInto(b);Wire.put16(b,6,0);Wire.put32(b,12,epoch);Wire.put64(b,20,index);Wire.put32(b,28,48000);Wire.put16(b,32,48);b[34]=2;b[35]=1;Wire.put16(b,36,192);b[49]=64 }
    @Test fun pcmIdentityLengthFlagsEpochAndSign() {
        val b=packet();assertEquals(48,AudioWire.parse(b,b.size,descriptor).frames)
        val wrong=b.copyOf();Wire.put64(wrong,40,99);rejects { AudioWire.parse(wrong,wrong.size,descriptor) }
        rejects { AudioWire.parse(b,b.size-1,descriptor) };rejects { AudioWire.parse(packet(epoch=2),b.size,descriptor) }
        assertEquals(4L,AudioWire.parse(packet(epoch=4),b.size,descriptor).epoch)
        val silent=b.copyOf();Wire.put16(silent,6,2);rejects { AudioWire.parse(silent,silent.size,descriptor) }
        assertEquals(-1f,AudioWire.sample(byteArrayOf(0,0,0x80.toByte()),0,24));assertTrue(AudioWire.sample(byteArrayOf(-1,-1,0x7f),0,24)>.999f)
    }
    @Test fun boundedRingReordersAndTracksMissing() {
        val r=PcmRing(48000,40);val b0=packet(0);val b2=packet(96);val b1=packet(48)
        r.offer(b0,AudioWire.parse(b0,b0.size,descriptor));r.offer(b2,AudioWire.parse(b2,b2.size,descriptor));r.offer(b1,AudioWire.parse(b1,b1.size,descriptor))
        val out=FloatArray(288);assertTrue(r.take(out,144));assertEquals(0L,r.missing);assertEquals(.5f,out[0]);assertEquals(.5f,out[96])
        val far=packet(10000);r.offer(far,AudioWire.parse(far,far.size,descriptor));assertTrue(r.size()<=1920);assertTrue(r.dropped>0)
    }
    private fun uf2(address: Long=0x10000000,family: Long=0xe48bff59): ByteArray=ByteArray(512).also { b-> fun put(at: Int,n: Long) { ByteBuffer.wrap(b,at,4).order(ByteOrder.LITTLE_ENDIAN).putInt(n.toInt()) };put(0,0x0a324655);put(4,0x9e5d5157);put(8,0x2000);put(12,address);put(16,256);put(20,0);put(24,1);put(28,family);put(508,0x0ab16f30) }
    @Test fun uf2ProtectsConfigurationAndRejectsOtherFamilies() { assertEquals(256,Uf2.parse(uf2()).payloadBytes);rejects { Uf2.parse(uf2(0x101fe000)) };rejects { Uf2.parse(uf2(family=0x1234)) };rejects { Uf2.parse(uf2()+uf2()) };rejects { Uf2.parse(ByteArray(511)) } }
    @Test fun formatsAndAddressValidation() { assertTrue(Wire.ipv4("192.168.8.78"));assertFalse(Wire.ipv4("256.1.1.1"));assertFalse(Wire.ipv4("host.local"));assertEquals(45,PcmFormat(44100,16).packetFrames);rejects { PcmFormat(192000,24).validate() } }
}
