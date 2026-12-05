package com.example.soundconvertclient.audio

import android.media.*
import android.net.Network
import android.os.Process
import com.example.soundconvertclient.protocol.*
import java.io.Closeable
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.locks.LockSupport
import kotlin.concurrent.thread
import kotlin.math.abs

/** A connected socket filters replies to the negotiated board endpoint before checking the echo. */
private fun verifyProbe(socket: DatagramSocket, descriptor: Descriptor, capture: Boolean = false) {
    val probe = AudioWire.probe(descriptor, capture)
    val reply = ByteArray(49)
    val packet = DatagramPacket(reply, reply.size)
    repeat(2) { attempt ->
        socket.send(DatagramPacket(probe, probe.size))
        try {
            packet.length = reply.size
            socket.receive(packet)
            require(packet.length == probe.size && reply.copyOf(probe.size).contentEquals(probe)) {
                if (capture) "输入 PROBE 验证失败" else "播放 PROBE 验证失败"
            }
            return
        } catch (e: SocketTimeoutException) {
            if (attempt == 1) throw e
        }
    }
}

class Playback(
    private val control: ControlClient,
    private val network: Network?,
    val limitMs: Int,
    private val report: (String) -> Unit,
    private val failure: (Exception) -> Unit
) : Closeable {
    private val active = AtomicBoolean(true)
    private val started = AtomicBoolean(false)
    private val remoteStopped = AtomicBoolean(false)
    private val deviceLock = Any()
    private val udp = DatagramSocket(null)
    @Volatile private var timeline: PlaybackTimeline? = null
    @Volatile private var track: AudioTrack? = null
    @Volatile var gain = 1f
    @Volatile var mute = false
    @Volatile var packets = 0L; private set
    @Volatile var invalid = 0L; private set
    @Volatile var underruns = 0; private set
    @Volatile var lastPacket = 0L; private set
    @Volatile var actualRoute = "尚未输出"; private set
    @Volatile var format = PcmFormat(); private set
    val bufferMs get() = timeline?.ring?.let { it.size() * 1000.0 / it.rate } ?: 0.0
    val missing get() = timeline?.ring?.missing ?: 0
    val dropped get() = timeline?.ring?.dropped ?: 0
    val localPort get() = udp.localPort
    val boardPort get() = timeline?.descriptor?.port ?: 0

    fun start(info: Obj, localPort: Int = 0, boardPort: Int = 0) {
        check(active.get() && started.compareAndSet(false, true)) { "播放会话已启动或已关闭" }
        try {
            require(limitMs in 4..100) { "软件缓冲上限必须为 4–100 ms" }
            require(info.obj("usb_emulation").text("state") == "RUNNING") { "USB 模拟未运行，请先在 USB 配置页启动" }
            val requested = PcmFormat.from(info.obj("usb").obj("format"))
            require(requested.channels == 2)
            network?.bindSocket(udp)
            udp.reuseAddress = false
            udp.bind(InetSocketAddress(localPort))
            udp.receiveBufferSize = 1048576
            udp.soTimeout = 1500
            val prepared = control.request("STREAM_PREPARE", mapOf(
                "direction" to "playback", "receive_port" to udp.localPort, "source_port" to boardPort,
                "packet_frames" to requested.packetFrames, "buffer_ms" to 4, "format" to requested.json(),
                "follow_usb" to true, "fec_mode" to "none", "codec" to "pcm"))
            val d = Descriptor.from(prepared)
            timeline = PlaybackTimeline(d, limitMs)
            require(d.format == requested && d.follow && prepared.text("codec", "pcm") == "pcm" &&
                prepared.text("fec_mode", "none") == "none" && (boardPort == 0 || d.port == boardPort)) {
                "播放协商结果不一致"
            }
            format = d.format
            check(active.get()) { "播放已取消" }
            udp.connect(InetSocketAddress(control.address, d.port))
            verifyProbe(udp, d)
            check(active.get()) { "播放已取消" }
            control.request("STREAM_START", mapOf("stream_id" to d.stream, "epoch" to d.epoch))
            check(active.get()) { "播放已取消" }
            udp.soTimeout = 250
            report("等待 USB 音源")
            thread(name = "uab-playback-receive", isDaemon = true) { receive() }
            thread(name = "uab-audio-track", isDaemon = true) { output() }
        } catch (e: Exception) {
            close(); stopRemote()
            throw e
        }
    }

    private fun receive() {
        try {
            val bytes = ByteArray(1201)
            val datagram = DatagramPacket(bytes, bytes.size)
            while (active.get()) {
                try {
                    datagram.length = bytes.size
                    udp.receive(datagram)
                } catch (e: SocketTimeoutException) {
                    if (System.nanoTime() - lastPacket > 1_000_000_000) report("等待 USB 音源")
                    continue
                }
                if (!active.get()) break
                try {
                    val p = timeline?.accept(bytes, datagram.length) ?: continue
                    format = p.format
                    if (p.flags and AudioWire.END != 0) {
                        report("等待 USB 音源")
                    } else {
                        packets++
                        lastPacket = System.nanoTime()
                    }
                } catch (e: IllegalArgumentException) {
                    invalid++
                }
            }
        } catch (e: Exception) {
            failed(e)
        }
    }

    private fun releaseTrack(output: AudioTrack?) {
        if (output == null) return
        synchronized(deviceLock) {
            if (track === output) track = null
            runCatching { output.pause() }
            runCatching { output.flush() }
            runCatching { output.release() }
        }
    }

    private fun output() {
        var currentRing: PcmRing? = null
        var output: AudioTrack? = null
        var ready = false
        var block = FloatArray(0)
        try {
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO)
            while (active.get()) {
                val r = timeline?.ring
                if (r == null) {
                    releaseTrack(output); output = null; currentRing = null
                    Thread.sleep(5)
                    continue
                }
                if (currentRing !== r) {
                    releaseTrack(output); output = null; currentRing = null
                    val min = AudioTrack.getMinBufferSize(r.rate, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_FLOAT)
                    require(min > 0) { "输出不支持源采样率 " + r.rate }
                    val created = AudioTrack.Builder()
                        .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
                            .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                        .setAudioFormat(AudioFormat.Builder().setSampleRate(r.rate)
                            .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).setEncoding(AudioFormat.ENCODING_PCM_FLOAT).build())
                        .setBufferSizeInBytes(maxOf(min, r.rate / 100 * 8))
                        .setTransferMode(AudioTrack.MODE_STREAM).build()
                    output = created
                    require(created.state == AudioTrack.STATE_INITIALIZED) { "AudioTrack 初始化失败" }
                    synchronized(deviceLock) {
                        check(active.get()) { "播放已取消" }
                        track = created
                        created.play()
                    }
                    currentRing = r
                    ready = false
                    block = FloatArray(maxOf(1, minOf(r.rate / 200, r.rate * limitMs / 2000)) * 2)
                }
                val frames = block.size / 2
                if (!ready && r.size() < minOf(r.rate * limitMs / 1000, maxOf(frames * 2, r.rate / 100))) {
                    Thread.sleep(2)
                    continue
                }
                ready = true
                if (!r.take(block, frames)) {
                    ready = false
                    report("缓冲中")
                    Thread.sleep(2)
                    continue
                }
                val volume = if (mute) 0f else gain.coerceIn(0f, 1f)
                for (i in block.indices) block[i] *= volume
                var offset = 0
                while (offset < block.size && active.get() && timeline?.ring === r) {
                    val n = output!!.write(block, offset, block.size - offset, AudioTrack.WRITE_BLOCKING)
                    check(n > 0) { "AudioTrack 写入失败 $n" }
                    offset += n
                }
                if (active.get() && timeline?.ring === r) {
                    actualRoute = output?.routedDevice?.productName?.toString() ?: "系统默认输出"
                    underruns = output?.underrunCount ?: 0
                    report("监听中")
                }
            }
        } catch (e: Exception) {
            failed(e)
        } finally {
            releaseTrack(output)
        }
    }

    private fun failed(e: Exception) {
        if (active.compareAndSet(true, false)) { close(); failure(e) }
    }

    fun keepalive() {
        if (!active.get()) return
        timeline?.descriptor?.let { control.request("STREAM_KEEPALIVE", mapOf("stream_id" to it.stream, "epoch" to it.epoch)) }
    }

    override fun close() {
        active.set(false)
        udp.close()
        synchronized(deviceLock) {
            runCatching { track?.pause() }
            runCatching { track?.flush() }
        }
    }

    fun stopRemote() {
        timeline?.descriptor?.let {
            if (remoteStopped.compareAndSet(false, true)) runCatching { control.request("STREAM_STOP", mapOf("stream_id" to it.stream)) }
        }
    }
}

class Capture(
    private val control: ControlClient,
    private val network: Network?,
    private val failure: (Exception) -> Unit
) : Closeable {
    private val active = AtomicBoolean(true)
    private val started = AtomicBoolean(false)
    private val remoteStopped = AtomicBoolean(false)
    private val deviceLock = Any()
    private val udp = DatagramSocket(null)
    private var workerStarted = false
    @Volatile private var record: AudioRecord? = null
    @Volatile private var descriptor: Descriptor? = null
    @Volatile var gain = 0.8f
    @Volatile var mute = false
    @Volatile var peak = 0f; private set
    @Volatile var packets = 0L; private set
    @Volatile var hostActive = false; private set
    @Volatile var actualRoute = "尚未采集"; private set
    val localPort get() = udp.localPort
    val boardPort get() = descriptor?.port ?: 0
    val format get() = descriptor?.format ?: PcmFormat(channels = 1)

    @android.annotation.SuppressLint("MissingPermission")
    fun start(info: Obj, localPort: Int = 0, boardPort: Int = 0) {
        check(active.get() && started.compareAndSet(false, true)) { "输入会话已启动或已关闭" }
        try {
            require(info.obj("usb_emulation").text("state") == "RUNNING") { "USB 模拟未运行，请先启动" }
            val requested = PcmFormat.from(info.obj("capture").obj("format"))
            require(requested.channels == 1)
            network?.bindSocket(udp)
            udp.bind(InetSocketAddress(localPort))
            udp.soTimeout = 1500
            val prepared = control.request("CAPTURE_PREPARE", mapOf("receive_port" to udp.localPort,
                "source_port" to boardPort, "format" to requested.json(), "priority" to "playback_first"))
            val d = Descriptor.from(prepared)
            descriptor = d
            require(d.format == requested && (boardPort == 0 || d.port == boardPort)) { "输入协商结果不一致" }
            hostActive = prepared.flag("host_active")
            check(active.get()) { "输入已取消" }
            udp.connect(InetSocketAddress(control.address, d.port))
            verifyProbe(udp, d, true)
            val min = AudioRecord.getMinBufferSize(requested.rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
            require(min > 0) { "手机不支持此采集采样率" }
            val recorder = AudioRecord.Builder().setAudioSource(MediaRecorder.AudioSource.MIC)
                .setAudioFormat(AudioFormat.Builder().setSampleRate(requested.rate)
                    .setChannelMask(AudioFormat.CHANNEL_IN_MONO).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
                .setBufferSizeInBytes(maxOf(min, requested.rate / 50 * 2)).build()
            synchronized(deviceLock) {
                record = recorder
                check(active.get()) { "输入已取消" }
                require(recorder.state == AudioRecord.STATE_INITIALIZED) { "AudioRecord 初始化失败" }
            }
            val running = control.request("CAPTURE_START", mapOf("stream_id" to d.stream))
            require(!running.containsKey("generation") || running.text("generation").toLongOrNull() == d.epoch) {
                "USB 麦克风代次已改变，请重新启用输入"
            }
            require(!running.containsKey("format") || PcmFormat.from(running.obj("format")) == d.format) {
                "USB 麦克风格式已改变，请重新启用输入"
            }
            hostActive = if (running.containsKey("active")) running.flag("active") else running.flag("host_active")
            synchronized(deviceLock) {
                check(active.get()) { "输入已取消" }
                recorder.startRecording()
                require(recorder.recordingState == AudioRecord.RECORDSTATE_RECORDING) { "麦克风未进入采集状态" }
                workerStarted = true
            }
            thread(name = "uab-microphone", isDaemon = true) { send(recorder, d) }
        } catch (e: Exception) {
            close(); stopRemote()
            throw e
        }
    }

    private fun send(recorder: AudioRecord, d: Descriptor) {
        try {
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO)
            val requested = d.format
            val samples = ShortArray(requested.packetFrames)
            val bytes = ByteArray(48 + samples.size * requested.frameBytes)
            val dg = DatagramPacket(bytes, bytes.size)
            var seq = 0L
            var index = 0L
            var remainder = 0
            var deadline = System.nanoTime()
            AudioWire.probe(d, true).copyInto(bytes)
            Wire.put16(bytes, 6, 0); Wire.put32(bytes, 28, requested.rate.toLong())
            bytes[34] = 1; bytes[35] = (if (requested.bits == 16) 1 else 2).toByte()
            while (active.get()) {
                remainder += requested.rate
                val frames = remainder / 1000
                remainder %= 1000
                var offset = 0
                while (offset < frames && active.get()) {
                    val n = recorder.read(samples, offset, frames - offset, AudioRecord.READ_BLOCKING)
                    check(n > 0) { "AudioRecord 读取失败 $n" }
                    offset += n
                }
                if (!active.get()) break
                val now = System.nanoTime()
                if (now - deadline > 20_000_000) { deadline = now; index += frames; seq++; continue }
                val volume = if (mute) 0f else gain.coerceIn(0f, 1f)
                var max = 0f
                for (i in 0 until frames) {
                    val value = (samples[i].toInt() * volume).toInt().coerceIn(-32768, 32767)
                    max = maxOf(max, abs(samples[i].toInt() / 32768f))
                    val at = 48 + i * requested.frameBytes
                    if (requested.bits == 16) {
                        bytes[at] = value.toByte(); bytes[at + 1] = (value shr 8).toByte()
                    } else {
                        bytes[at] = 0; bytes[at + 1] = value.toByte(); bytes[at + 2] = (value shr 8).toByte()
                    }
                }
                peak = max
                Wire.put32(bytes, 16, seq++); Wire.put64(bytes, 20, index)
                Wire.put16(bytes, 32, frames); Wire.put16(bytes, 36, frames * requested.frameBytes)
                dg.length = 48 + frames * requested.frameBytes
                val wait = deadline - System.nanoTime()
                if (wait > 0) LockSupport.parkNanos(wait)
                if (!active.get()) break
                udp.send(dg)
                index += frames; packets++; deadline += 1_000_000
                actualRoute = recorder.routedDevice?.productName?.toString() ?: "系统默认麦克风"
            }
        } catch (e: Exception) {
            failed(e)
        } finally {
            releaseRecorder(recorder)
        }
    }

    private fun releaseRecorder(recorder: AudioRecord?) {
        if (recorder == null) return
        synchronized(deviceLock) {
            if (record === recorder) record = null
            runCatching { recorder.stop() }
            runCatching { recorder.release() }
        }
    }

    private fun failed(e: Exception) {
        if (active.compareAndSet(true, false)) { close(); failure(e) }
    }

    fun keepalive() {
        if (!active.get()) return
        descriptor?.let { d ->
            val data = control.request("CAPTURE_KEEPALIVE", mapOf("stream_id" to d.stream))
            if (!active.get()) return
            // Current firmware returns capture_json(): active/generation, rather than PREPARE's host_active.
            if (data.containsKey("generation") && data.text("generation").toLongOrNull() != d.epoch ||
                data.containsKey("format") && PcmFormat.from(data.obj("format")) != d.format) {
                failed(IllegalStateException("USB 麦克风格式或代次已改变，请重新启用输入"))
                return
            }
            hostActive = if (data.containsKey("active")) data.flag("active") else data.flag("host_active")
        }
    }

    override fun close() {
        active.set(false)
        udp.close()
        synchronized(deviceLock) {
            runCatching { record?.stop() }
            if (!workerStarted) releaseRecorder(record)
        }
    }

    fun stopRemote() {
        descriptor?.let {
            if (remoteStopped.compareAndSet(false, true)) runCatching { control.request("CAPTURE_STOP", mapOf("stream_id" to it.stream)) }
        }
    }
}
