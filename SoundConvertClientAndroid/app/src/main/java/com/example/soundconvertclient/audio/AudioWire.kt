package com.example.soundconvertclient.audio

import com.example.soundconvertclient.protocol.*

data class PcmFormat(val rate: Int = 48000, val bits: Int = 16, val channels: Int = 2) {
    val frameBytes get() = bits / 8 * channels
    val packetFrames get() = (rate + 999) / 1000
    fun json(): Obj = mapOf("sample_rate" to rate, "bits" to bits, "channels" to channels,
        "sample_format" to if (bits == 16) "S16LE" else "S24LE_PACKED")
    val label get() = (rate / 1000.0).toString() + " kHz / $bits-bit / $channels 声道"

    fun validate() {
        require(bits == 16 || bits == 24)
        require(when (channels) {
            2 -> when (rate) { 44100, 48000, 88200, 96000 -> true; 176400, 192000 -> bits == 16; else -> false }
            1 -> when (rate) { 8000, 16000, 32000, 44100, 48000, 96000 -> true; else -> false }
            else -> false
        }) { "不支持的 PCM 格式" }
    }

    companion object {
        fun from(o: Obj): PcmFormat {
            val bits = when (o.text("sample_format")) {
                "S16LE" -> 16
                "S24LE_PACKED" -> 24
                "" -> o.number("bits", 16)
                else -> throw IllegalArgumentException("未知 PCM 编码")
            }
            require(!o.containsKey("bits") || o.number("bits", -1) == bits) { "PCM 位深与编码不一致" }
            return PcmFormat(o.number("sample_rate", 48000), bits, o.number("channels", 2)).also { it.validate() }
        }
    }
}

data class Descriptor(val stream: Long, val epoch: Long, val token: Long, val port: Int,
    val format: PcmFormat, val follow: Boolean = false) {
    companion object {
        fun from(o: Obj) = Descriptor(o.text("stream_id").toLong(), o.text("epoch").toLong(),
            o.text("session_token").toULong().toLong(), o.number("source_port"),
            PcmFormat.from(o.obj("format")), o.flag("follow_usb")).also {
                require(it.stream in 1..0xffffffffL && it.epoch in 0..0xffffffffL &&
                    it.token != 0L && it.port in 1024..65535) { "无效的音频会话描述" }
            }
    }
}

data class Packet(val epoch: Long, val sequence: Long, val index: Long, val frames: Int,
    val flags: Int, val format: PcmFormat)

object AudioWire {
    const val DISCONTINUITY = 1
    const val SILENCE = 2
    const val END = 4
    const val PROBE = 8

    fun probe(d: Descriptor, capture: Boolean = false) = ByteArray(48).also { b ->
        (if (capture) "UABM" else "UABA").toByteArray().copyInto(b)
        b[4] = 1; b[5] = 48
        Wire.put16(b, 6, PROBE); Wire.put32(b, 8, d.stream); Wire.put32(b, 12, d.epoch)
        Wire.put64(b, 40, d.token)
    }

    fun parse(b: ByteArray, n: Int, d: Descriptor): Packet {
        require(n in 48..1200 && n <= b.size) { "音频报文长度不合法" }
        require(Wire.magic(b, "UABA") && b[4].toInt() == 1 && b[5].toInt() == 48 &&
            Wire.u16(b, 38) == 0 && Wire.u16(b, 36) == n - 48)
        val epoch = Wire.u32(b, 12)
        val flags = Wire.u16(b, 6)
        val frames = Wire.u16(b, 32)
        val index = Wire.u64(b, 20)
        require(Wire.u32(b, 8) == d.stream && Wire.u64(b, 40) == d.token &&
            (epoch == d.epoch || d.follow && (epoch - d.epoch).toInt() > 0)) { "陈旧音频会话" }
        require((flags and 15) == flags && (flags and (END or PROBE)) != (END or PROBE))
        if (flags and PROBE != 0) {
            require(flags == PROBE && n == 48 && frames == 0 && Wire.u32(b, 28) == 0L &&
                b[34] == 0.toByte() && b[35] == 0.toByte() && Wire.u32(b, 16) == 0L && index == 0L)
            return Packet(epoch, 0, 0, 0, flags, d.format)
        }
        val format = PcmFormat(Wire.u32(b, 28).toInt(), when (b[35].toInt()) {
            1 -> 16; 2 -> 24; else -> throw IllegalArgumentException("未知 PCM 编码")
        }, b[34].toInt())
        format.validate()
        require(format.channels == 2 && (epoch != d.epoch || format == d.format) &&
            frames <= format.packetFrames && (frames > 0 || flags and END != 0) &&
            n == 48 + frames * format.frameBytes)
        require(index.toULong() <= ULong.MAX_VALUE - frames.toULong()) { "样本位置溢出" }
        if (flags and SILENCE != 0) require((48 until n).all { b[it] == 0.toByte() })
        return Packet(epoch, Wire.u32(b, 16), index, frames, flags, format)
    }

    fun sample(b: ByteArray, o: Int, bits: Int): Float = when (bits) {
        16 -> (((b[o].toInt() and 255) or (b[o + 1].toInt() shl 8)).toShort().toInt() / 32768f)
        24 -> (((b[o].toInt() and 255) or ((b[o + 1].toInt() and 255) shl 8) or
            (b[o + 2].toInt() shl 16)) / 8388608f)
        else -> throw IllegalArgumentException("未知 PCM 位深")
    }
}

/** Sole receive-thread owner. Sequence barriers prevent an old reset/END from reviving a timeline. */
internal class PlaybackTimeline(initial: Descriptor, private val limitMs: Int) {
    @Volatile var descriptor = initial; private set
    @Volatile var ring: PcmRing? = null; private set
    private var highestSequence: Long? = null
    private var barrier: Long? = null

    fun accept(bytes: ByteArray, length: Int): Packet? {
        val p = AudioWire.parse(bytes, length, descriptor)
        if (p.flags == AudioWire.PROBE) return null
        if (p.epoch != descriptor.epoch) {
            descriptor = descriptor.copy(epoch = p.epoch, format = p.format)
            ring = null; highestSequence = null; barrier = null
        }
        if (barrier?.let { (p.sequence - it).toInt() <= 0 } == true) return null
        val newest = highestSequence?.let { (p.sequence - it).toInt() > 0 } ?: true
        if (p.flags and AudioWire.END != 0) {
            if (!newest) return null
            ring = null; highestSequence = p.sequence; barrier = p.sequence
            return p
        }
        if (p.flags and AudioWire.DISCONTINUITY != 0) {
            if (!newest) return null
            ring = PcmRing(p.format.rate, limitMs); barrier = p.sequence
        }
        if (ring == null) ring = PcmRing(p.format.rate, limitMs)
        if (newest) highestSequence = p.sequence
        return if (ring!!.offer(bytes, p) > 0) p else null
    }
}

/** Timestamp-indexed, bounded ring. Valid in-window frames survive trimming and first arrival wins. */
class PcmRing(val rate: Int, val limitMs: Int) {
    init { require(rate in 1..192000 && limitMs in 4..100) }
    private val capacity = (rate * limitMs / 1000).coerceAtLeast(1)
    private val samples = FloatArray(capacity * 2)
    private val markers = LongArray(capacity)
    private val valid = BooleanArray(capacity)
    var read = 0L; private set
    var end = 0L; private set
    var started = false; private set
    @Volatile var dropped = 0L; private set
    @Volatile var missing = 0L; private set
    @Volatile var duplicates = 0L; private set

    @Synchronized fun offer(b: ByteArray, p: Packet): Int {
        require(p.frames > 0 && p.frames <= capacity && p.format.channels == 2 && p.format.rate == rate &&
            b.size >= 48 + p.frames * p.format.frameBytes &&
            p.index.toULong() <= ULong.MAX_VALUE - p.frames.toULong())
        if (!started) { read = p.index; end = read; started = true }
        val next = p.index + p.frames
        if (next.toULong() <= read.toULong()) { addDropped(p.frames.toULong()); return 0 }
        if (next.toULong() - read.toULong() > capacity.toULong()) {
            // A distant new burst starts at its first frame, without manufacturing a queue of holes.
            val nextRead = if (p.index.toULong() > end.toULong() &&
                p.index.toULong() - end.toULong() > capacity.toULong()) p.index else next - capacity
            addDropped(nextRead.toULong() - read.toULong())
            read = nextRead
            if (end.toULong() < read.toULong()) end = read
            // Tags identify exact indices; clearing the whole ring here would erase retained frames.
        }
        var accepted = 0
        for (f in 0 until p.frames) {
            val index = p.index + f
            if (index.toULong() < read.toULong()) { addDropped(1uL); continue }
            val slot = (index.toULong() % capacity.toULong()).toInt()
            if (valid[slot] && markers[slot] == index) { duplicates++; continue }
            markers[slot] = index; valid[slot] = true
            val offset = 48 + f * p.format.frameBytes
            samples[slot * 2] = AudioWire.sample(b, offset, p.format.bits)
            samples[slot * 2 + 1] = AudioWire.sample(b, offset + p.format.bits / 8, p.format.bits)
            accepted++
        }
        if (next.toULong() > end.toULong()) end = next
        return accepted
    }

    private fun addDropped(count: ULong) {
        dropped += minOf(count, (Long.MAX_VALUE - dropped).toULong()).toLong()
    }

    @Synchronized fun size() = (end.toULong() - read.toULong()).coerceAtMost(capacity.toULong()).toInt()

    @Synchronized fun take(out: FloatArray, frames: Int): Boolean {
        require(frames in 1..capacity && out.size >= frames * 2)
        if (size() < frames) return false
        for (f in 0 until frames) {
            val slot = (read.toULong() % capacity.toULong()).toInt()
            if (valid[slot] && markers[slot] == read) {
                out[f * 2] = samples[slot * 2]; out[f * 2 + 1] = samples[slot * 2 + 1]
            } else { out[f * 2] = 0f; out[f * 2 + 1] = 0f; missing++ }
            valid[slot] = false; read++
        }
        return true
    }
}
