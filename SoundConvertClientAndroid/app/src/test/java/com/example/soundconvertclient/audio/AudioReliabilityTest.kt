package com.example.soundconvertclient.audio

import com.example.soundconvertclient.protocol.Wire
import org.junit.Assert.*
import org.junit.Test

class AudioReliabilityTest {
    private val format = PcmFormat()
    private val descriptor = Descriptor(7, 3, -1, 52000, format, true)

    private fun rejects(block: () -> Unit) {
        try { block(); fail("应拒绝非法输入") } catch (_: IllegalArgumentException) { }
    }

    private fun packet(index: Long = 0, sequence: Long = 0, epoch: Long = 3, flags: Int = 0,
        format: PcmFormat = this.format, frames: Int = format.packetFrames, sample: Int = 16384): ByteArray {
        val b = ByteArray(48 + frames * format.frameBytes)
        AudioWire.probe(descriptor).copyInto(b)
        Wire.put16(b, 6, flags); Wire.put32(b, 12, epoch); Wire.put32(b, 16, sequence)
        Wire.put64(b, 20, index); Wire.put32(b, 28, format.rate.toLong()); Wire.put16(b, 32, frames)
        b[34] = format.channels.toByte(); b[35] = (if (format.bits == 16) 1 else 2).toByte()
        Wire.put16(b, 36, frames * format.frameBytes)
        for (frame in 0 until frames) for (channel in 0 until format.channels) {
            val at = 48 + frame * format.frameBytes + channel * format.bits / 8
            b[at] = sample.toByte(); b[at + 1] = (sample shr 8).toByte()
            if (format.bits == 24) b[at + 2] = (sample shr 16).toByte()
        }
        return b
    }

    private fun PlaybackTimeline.accept(bytes: ByteArray) = accept(bytes, bytes.size)
    private fun PcmRing.offer(bytes: ByteArray) = offer(bytes, AudioWire.parse(bytes, bytes.size, descriptor))

    @Test fun parserRejectsTruncatedBackingArrayAndCompositeProbe() {
        val b = packet()
        rejects { AudioWire.parse(b.copyOf(47), b.size, descriptor) }
        rejects { AudioWire.parse(b, b.size + 1, descriptor) }
        for (flags in listOf(9, 10, 11, 12, 16)) {
            val malformed = b.copyOf(); Wire.put16(malformed, 6, flags)
            rejects { AudioWire.parse(malformed, malformed.size, descriptor) }
        }
    }

    @Test fun parserRejectsNonzeroSilenceAndUnsignedIndexOverflow() {
        val silent = packet(flags = AudioWire.SILENCE, sample = 0)
        assertEquals(48, AudioWire.parse(silent, silent.size, descriptor).frames)
        silent[48] = 1
        rejects { AudioWire.parse(silent, silent.size, descriptor) }
        val overflow = packet(index = -20)
        rejects { AudioWire.parse(overflow, overflow.size, descriptor) }
    }

    @Test fun formatRejectsUnknownEncodingAndConflictingBitDepth() {
        rejects { PcmFormat.from(format.json() + ("sample_format" to "FLOAT")) }
        rejects { PcmFormat.from(format.json() + ("bits" to 24)) }
        rejects { PcmFormat(192000, 24).validate() }
        for (f in listOf(PcmFormat(44100), PcmFormat(88200, 24), PcmFormat(96000, 24),
            PcmFormat(176400), PcmFormat(192000))) assertEquals(f, PcmFormat.from(f.json()))
    }

    @Test fun descriptorKeepsFullUnsignedTokenAndRejectsZero() {
        val obj = mapOf("stream_id" to "4294967295", "epoch" to "4294967295",
            "session_token" to "18446744073709551615", "source_port" to 52000, "format" to format.json())
        val d = Descriptor.from(obj)
        assertEquals(-1L, d.token); assertEquals(0xffffffffL, d.epoch)
        rejects { Descriptor.from(obj + ("session_token" to "0")) }
    }

    @Test fun epochComparisonWrapsAndRejectsAmbiguousHalfRange() {
        val d = descriptor.copy(epoch = 0xffffffffL)
        val next = packet(epoch = 0)
        assertEquals(0L, AudioWire.parse(next, next.size, d).epoch)
        val old = packet(epoch = 0xfffffffeL)
        rejects { AudioWire.parse(old, old.size, d) }
        val ambiguous = packet(epoch = 0x7fffffffL)
        rejects { AudioWire.parse(ambiguous, ambiguous.size, d) }
    }

    @Test fun duplicateAndOldDiscontinuityDoNotResetPlayback() {
        val timeline = PlaybackTimeline(descriptor, 40)
        val reset = packet(sequence = 10, flags = AudioWire.DISCONTINUITY)
        assertNotNull(timeline.accept(reset))
        val ring = timeline.ring
        assertNotNull(timeline.accept(packet(index = 48, sequence = 11)))
        assertNull(timeline.accept(reset))
        assertNull(timeline.accept(packet(index = 1000, sequence = 9, flags = AudioWire.DISCONTINUITY)))
        assertSame(ring, timeline.ring)
        assertEquals(96, ring!!.size())
    }

    @Test fun endClearsQueueAndLatePacketsCannotReviveIt() {
        val timeline = PlaybackTimeline(descriptor, 40)
        timeline.accept(packet(sequence = 10))
        assertNotNull(timeline.accept(packet(index = 48, sequence = 11, flags = AudioWire.END, frames = 0)))
        assertNull(timeline.ring)
        assertNull(timeline.accept(packet(sequence = 10)))
        assertNull(timeline.accept(packet(index = 48, sequence = 11, flags = AudioWire.END, frames = 0)))
        assertNull(timeline.ring)
        assertNotNull(timeline.accept(packet(index = 48, sequence = 12)))
        assertEquals(48, timeline.ring!!.size())
    }

    @Test fun oldEndCannotClearNewerAudio() {
        val timeline = PlaybackTimeline(descriptor, 40)
        timeline.accept(packet(sequence = 20))
        val ring = timeline.ring
        assertNull(timeline.accept(packet(sequence = 19, flags = AudioWire.END, frames = 0)))
        assertSame(ring, timeline.ring)
    }

    @Test fun sequenceBarrierWrapsAtUint32Boundary() {
        val timeline = PlaybackTimeline(descriptor, 40)
        timeline.accept(packet(sequence = 0xfffffffeL))
        timeline.accept(packet(index = 48, sequence = 0xffffffffL, flags = AudioWire.DISCONTINUITY))
        timeline.accept(packet(index = 96, sequence = 0))
        assertNull(timeline.accept(packet(sequence = 0xfffffffeL, flags = AudioWire.DISCONTINUITY)))
        assertEquals(96, timeline.ring!!.size())
    }

    @Test fun newEpochAndFormatDiscardOldTimeline() {
        val timeline = PlaybackTimeline(descriptor, 40)
        timeline.accept(packet(sequence = 100))
        val oldRing = timeline.ring
        val nextFormat = PcmFormat(96000, 24)
        timeline.accept(packet(sequence = 0, epoch = 4, format = nextFormat))
        assertNotSame(oldRing, timeline.ring)
        assertEquals(nextFormat, timeline.descriptor.format)
        assertEquals(96000, timeline.ring!!.rate)
        rejects { timeline.accept(packet(epoch = 3)) }
    }

    @Test fun probeNeverAdvancesTimelineOrQueuesPcm() {
        val timeline = PlaybackTimeline(descriptor, 40)
        assertNull(timeline.accept(AudioWire.probe(descriptor.copy(epoch = 4))))
        assertEquals(3L, timeline.descriptor.epoch)
        assertNull(timeline.ring)
    }

    @Test fun trimmingPreservesEveryFrameRemainingInsideWindow() {
        val r = PcmRing(48000, 4)
        for (i in 0..4) r.offer(packet(index = i * 48L))
        assertEquals(48L, r.read); assertEquals(192, r.size()); assertEquals(48L, r.dropped)
        val out = FloatArray(384)
        assertTrue(r.take(out, 192))
        assertEquals(0L, r.missing)
        assertTrue(out.all { it == .5f })
    }

    @Test fun duplicatesCannotOverwriteAcceptedPcmAndLateDataCannotReplay() {
        val r = PcmRing(48000, 40)
        assertEquals(48, r.offer(packet(sample = 16384)))
        assertEquals(0, r.offer(packet(sample = -16384)))
        assertEquals(48L, r.duplicates)
        val out = FloatArray(96)
        assertTrue(r.take(out, 48)); assertTrue(out.all { it == .5f })
        assertEquals(0, r.offer(packet()))
        assertEquals(0, r.size()); assertEquals(48L, r.dropped)
    }

    @Test fun holeAtSignedBoundaryIsConcealedAndCountedExactlyOnce() {
        val r = PcmRing(48000, 40)
        r.offer(packet(index = Long.MAX_VALUE - 23, frames = 24))
        r.offer(packet(index = Long.MIN_VALUE + 24, frames = 24))
        val out = FloatArray(144)
        assertTrue(r.take(out, 72)); assertEquals(24L, r.missing)
        assertTrue(out.take(48).all { it == .5f })
        assertTrue(out.drop(48).take(48).all { it == 0f })
        assertTrue(out.drop(96).all { it == .5f })
    }

    @Test fun distantBurstStartsFreshAndUnsignedDistanceCannotOverflowQueue() {
        val r = PcmRing(48000, 40)
        r.offer(packet())
        r.offer(packet(index = Long.MIN_VALUE))
        assertEquals(Long.MIN_VALUE, r.read); assertEquals(48, r.size())
        assertEquals(Long.MAX_VALUE, r.dropped)
        val out = FloatArray(96)
        assertTrue(r.take(out, 48)); assertEquals(0L, r.missing)
        assertTrue(out.all { it == .5f })
    }

    @Test fun invalidOutputSizeDoesNotConsumeQueuedFrames() {
        val r = PcmRing(48000, 40)
        r.offer(packet())
        rejects { r.take(FloatArray(2), 48) }
        rejects { r.take(FloatArray(0), 0) }
        assertEquals(48, r.size()); assertEquals(0L, r.read)
    }
}
