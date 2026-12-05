package com.example.soundconvertclient.session

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioFocusRequest
import android.media.AudioManager
import android.net.*
import android.net.wifi.WifiManager
import android.os.Build
import com.example.soundconvertclient.audio.*
import com.example.soundconvertclient.protocol.*
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import java.net.*
import java.security.SecureRandom
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.Executors

data class Lan(val network: Network,val address: String,val label: String)
data class BridgeState(
    val networks: List<Lan> = emptyList(),val selected: Int=0,val devices: List<Wire.Device> = emptyList(),
    val discovering: Boolean=false,val busy: String="",val connected: Boolean=false,val owner: Boolean=false,
    val deviceId: String="",val address: String="",val name: String="尚未连接声卡",val firmware: String="",
    val info: Obj=emptyMap(),val config: Obj=emptyMap(),val capabilities: Obj=emptyMap(),val stats: Obj=emptyMap(),
    val playback: String="未启用",val capture: String="未启用",val playing: Boolean=false,val capturing: Boolean=false,
    val output: String="系统默认输出",val input: String="手机麦克风",val format: String="等待音源",val captureFormat: String="尚未采集",
    val packets: Long=0,val invalid: Long=0,val missing: Long=0,val dropped: Long=0,val underruns: Int=0,
    val buffer: Double=0.0,val history: List<Float> = emptyList(),val peak: Float=0f,val sent: Long=0,val hostActive: Boolean=false,
    val gain: Float=1f,val muted: Boolean=false,val captureGain: Float=.8f,val captureMuted: Boolean=false,val bufferLimit: Int=40,
    val internalVolume: Int=80,val internalMute: Boolean=false,val mediaVolume: Int=0,
    val error: String="",val message: String="",val log: List<String> = emptyList(),val demo: Boolean=false,
    val background: Boolean=true,val reconnect: Boolean=true,val connectRecent: Boolean=true,val pauseUnplug: Boolean=true,
    val transaction: String="",val transactionPhase: String="",val transactionDevice: String="",val pendingUsbRevision: String="",
    val transactionKind: String="",val transactionOriginalAddress: String="",val transactionCandidateAddress: String="",val transactionTimeoutSeconds: Int=0,
    val ports: List<Int> = listOf(0,0,0,0),val actualPorts: String="尚未协商"
) {
    val writable get()=connected && owner && !demo && busy.isBlank()
    val usbState get()=info.obj("usb_emulation").text("state","UNKNOWN")
    val role get()=if(owner) "管理连接" else "只读连接"
}

class BridgeController(private val context: Context,private val foreground: (Boolean,Boolean)->Unit,private val idle: ()->Unit) {
    // All lifecycle changes share one dispatcher. Audio workers own only their backend;
    // their callbacks enqueue a generation-checked session transition here.
    private val dispatcher=Executors.newSingleThreadExecutor { task -> Thread(task,"uab-session").apply { isDaemon=true } }.asCoroutineDispatcher()
    private val scope=CoroutineScope(SupervisorJob()+dispatcher)
    private val prefs=context.getSharedPreferences("bridge",Context.MODE_PRIVATE)
    private var transactionRecord=runCatching { prefs.getString("transaction_record",null)?.let(TransactionRecord::decode) }.getOrNull()
    private val mutable=MutableStateFlow(BridgeState(background=prefs.getBoolean("background",true),reconnect=prefs.getBoolean("reconnect",true),connectRecent=prefs.getBoolean("recent",true),pauseUnplug=prefs.getBoolean("unplug",true),transaction=prefs.getString("transaction","") ?: "",transactionPhase=prefs.getString("phase","") ?: "",transactionDevice=prefs.getString("transaction_device","") ?: "",pendingUsbRevision=prefs.getString("usb_revision","") ?: "",transactionKind=transactionRecord?.kind ?: "",transactionOriginalAddress=transactionRecord?.originalAddress ?: "",transactionCandidateAddress=transactionRecord?.candidateAddress ?: "",transactionTimeoutSeconds=transactionRecord?.timeoutSeconds ?: 0))
    val state=mutable.asStateFlow()
    @Volatile private var client: ControlClient?=null
    @Volatile private var opening: ControlClient?=null
    @Volatile private var sessionNetwork: Network?=null
    private var sessionPort=49161
    private var playback: Playback?=null
    private var capture: Capture?=null
    private val generation=AtomicLong()
    private val playbackSerial=AtomicLong()
    private var discoverSocket: DatagramSocket?=null
    private var discoveryJob: Job?=null
    private val discoverySerial=AtomicLong()
    private var operation: Job?=null
    private val operationSerial=AtomicLong()
    private val manager=context.getSystemService(ConnectivityManager::class.java)
    private val audio=context.getSystemService(AudioManager::class.java)
    private var focus: AudioFocusRequest?=null
    private var lastStatus=0L
    private var reconnectJob: Job?=null
    @Volatile private var intentionalDisconnect=true
    private var transactionVerified=false
    private val callback=object: ConnectivityManager.NetworkCallback() { override fun onAvailable(network: Network) { refreshNetworks() }; override fun onLost(network: Network) { if(sessionNetwork==network) { val lost=client;lost?.close();scope.launch { lostConnection(lost) } };refreshNetworks() };override fun onLinkPropertiesChanged(network: Network,props: LinkProperties) { refreshNetworks() } }
    init {
        refreshNetworks();manager.registerNetworkCallback(NetworkRequest.Builder().addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(),callback)
        scope.launch { while(isActive) { delay(250);sample();val c=client ?: continue
            if(c.closed) { lostConnection();continue }
            try { playback?.keepalive();capture?.keepalive();if(System.currentTimeMillis()-lastStatus>=3000 && state.value.busy.isEmpty()) { refresh(c);lastStatus=System.currentTimeMillis() } }
            catch(e: Exception) { if(c.closed) lostConnection() else log("保活：${e.message}") }
        } }
    }
    private fun change(block: (BridgeState)->BridgeState) { mutable.update(block) }
    fun refreshNetworks() { val previous=state.value.networks.getOrNull(state.value.selected)?.network
        val networks=manager.allNetworks.mapNotNull { n -> val caps=manager.getNetworkCapabilities(n) ?: return@mapNotNull null;val type=when { caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)->"Wi-Fi";caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)->"有线网络";else->return@mapNotNull null };val ip=manager.getLinkProperties(n)?.linkAddresses?.firstOrNull { it.address is Inet4Address }?.address?.hostAddress ?: return@mapNotNull null;Lan(n,ip,"$type · $ip") }
        change { it.copy(networks=networks,selected=networks.indexOfFirst { n->n.network==previous }.coerceAtLeast(0)) }
    }
    private fun selectedNetwork()=state.value.networks.getOrNull(state.value.selected)?.network
    fun selectNetwork(index: Int) { if(index in state.value.networks.indices && index!=state.value.selected) { cancelDiscovery();disconnect();change { it.copy(selected=index,devices=emptyList()) } } }
    fun log(text: String) { val line=java.text.SimpleDateFormat("HH:mm:ss",java.util.Locale.ROOT).format(java.util.Date())+"  "+text;change { it.copy(log=(it.log+line).takeLast(300)) } }
    fun clearError()=change { it.copy(error="",message="") }
    fun message(text: String)=change { it.copy(message=text) }
    @Synchronized private fun runOperation(label: String,action: suspend ()->Unit) {
        if(state.value.busy.isNotBlank()) return
        val serial=operationSerial.incrementAndGet()
        change { it.copy(busy=label,error="",message="") }
        operation=scope.launch {
            try { ensureActive();action() }
            catch(e: CancellationException) { throw e }
            catch(e: Exception) { if(serial==operationSerial.get()) { if(label=="正在连接声卡") disconnectCore();change { it.copy(error=e.message ?: e.javaClass.simpleName) };log("$label：${e.message}") } }
            finally { if(serial==operationSerial.get()) { change { it.copy(busy="") };syncForeground() } }
        }
    }

    private fun syncForeground() {
        try { if(client==null) idle() else foreground(playback!=null,capture!=null) }
        catch(e: Exception) {
            // Promotion may fail after Android has revoked a permission or background
            // eligibility. A failed notification must never leave capture running.
            intentionalDisconnect=true
            client?.close();opening?.close()
            stopCaptureCore(false);stopPlaybackCore(false)
            client=null;sessionNetwork=null
            change { it.copy(connected=false,owner=false,busy="",error="无法维持前台运行，已停止会话：${e.message}") }
            runCatching { idle() }
        }
    }
    fun discover() {
        if(state.value.demo) { message("演示模式不访问设备");return };discoveryJob?.cancel();discoverSocket?.close()
        val n=selectedNetwork() ?: run { change { it.copy(error="请连接 Wi-Fi 或有线局域网") };return }
        val serial=discoverySerial.incrementAndGet()
        change { it.copy(discovering=true,error="") }
        discoveryJob=scope.launch(Dispatchers.IO) { val found=linkedMapOf<String,Wire.Device>();val wifi=context.applicationContext.getSystemService(WifiManager::class.java);val lock=wifi.createMulticastLock("SoundConvert discovery")
            try { lock.acquire();DatagramSocket(null).use { socket -> discoverSocket=socket;n.bindSocket(socket);socket.bind(InetSocketAddress(0));socket.broadcast=true;socket.soTimeout=200
                val id=SecureRandom().nextLong();val request=Wire.discover(id,socket.localPort);val deadline=System.nanoTime()+2_500_000_000;var nextSend=0L;var sent=0;val bytes=ByteArray(1025);val packet=DatagramPacket(bytes,bytes.size)
                while(isActive && System.nanoTime()<deadline) { if(sent<3 && System.nanoTime()>=nextSend) { socket.send(DatagramPacket(request,request.size,InetAddress.getByName("255.255.255.255"),49160));sent++;nextSend=System.nanoTime()+500_000_000 }
                    try { packet.length=bytes.size;socket.receive(packet);val d=Wire.discovery(bytes.copyOf(packet.length),id);found[d.id]=d;if(isActive && serial==discoverySerial.get()) change { it.copy(devices=found.values.toList()) } } catch(e: SocketTimeoutException) {} catch(e: IllegalArgumentException) { log("已忽略非法发现回复") }
                }
            };if(isActive && serial==discoverySerial.get()) { if(found.isEmpty()) message("当前网络没有应答。确认开发板联网；AP 隔离可能阻断广播，也可手动连接。") else message("发现 ${found.size} 块声卡") }
            } catch(e: Exception) { if(isActive && serial==discoverySerial.get()) change { it.copy(error="搜索失败：${e.message}") } } finally { if(lock.isHeld) lock.release();if(serial==discoverySerial.get()) { discoverSocket=null;change { it.copy(discovering=false) } } }
        }
    }
    fun cancelDiscovery() { discoverySerial.incrementAndGet();discoveryJob?.cancel();discoverSocket?.close();change { it.copy(discovering=false) } }
    fun connect(ip: String,port: Int,id: String?=null) {
        if(!Wire.ipv4(ip) || ip=="0.0.0.0" || port !in 1..65535) { change { it.copy(error="请输入有效 IPv4 和 1–65535 端口") };return }
        if(state.value.demo) change { it.copy(demo=false) }
        runOperation("正在连接声卡") { cancelDiscovery();reconnectJob?.cancel();disconnectCore();intentionalDisconnect=false;val g=generation.get();val n=selectedNetwork() ?: error("请先选择局域网网络")
            foreground(false,false)
            val expected=id ?: state.value.transactionDevice.takeIf { state.value.transaction.isNotBlank() }
            val c=ControlClient(ip,port,n,expected) { candidate -> opening=candidate;if(g!=generation.get()) candidate.close() }
            opening=null
            if(g!=generation.get() || !currentCoroutineContext().isActive) { c.close();return@runOperation }
            client=c;sessionNetwork=n;sessionPort=port
            change { it.copy(connected=true,owner=c.owner,deviceId=c.deviceId,address=ip,error="") };refresh(c,true)
            prefs.edit().putString("last_id",c.deviceId).putString("last_ip",ip).putInt("last_port",port).putString("last_lan",state.value.networks.getOrNull(state.value.selected)?.address).apply()
            log("连接 ${c.deviceId} · ${state.value.role}");message("已建立${state.value.role}")
            if(c.owner && state.value.usbState=="RUNNING" && state.value.transaction.isBlank()) runCatching { startPlaybackCore() }.onFailure { message("已连接；监听未启动：${it.message}") }
        }
    }
    fun connectRecent() { val s=state.value;if(s.connectRecent && s.networks.isNotEmpty() && !s.connected && !s.demo && s.transaction.isBlank()) { val ip=prefs.getString("last_ip",null);val id=prefs.getString("last_id",null);if(ip!=null && id!=null && prefs.getString("last_lan",null)==s.networks[s.selected].address) connect(ip,prefs.getInt("last_port",49161),id) } }
    fun cancelConnection()=disconnect()
    private fun refresh(c: ControlClient,full: Boolean=false) {
        val info=c.request("GET_INFO");val config=if(full) c.request("GET_CONFIG") else state.value.config;val caps=if(full) c.request("GET_CAPABILITIES") else state.value.capabilities
        ensureCurrent(c)
        change { it.copy(info=info,config=config,capabilities=caps,name=info.text("model","W5500-EVB-Pico2"),firmware=info.text("firmware_version",info.text("firmware")),internalVolume=info.obj("internal_volume").number("percent",it.internalVolume),internalMute=info.obj("internal_volume").flag("mute")) }
    }
    fun refresh()=runOperation("刷新状态") { val c=requireClient();refresh(c,true);val stats=c.request("GET_STATS");ensureCurrent(c);change { it.copy(stats=stats) } }
    private fun ensureCurrent(c: ControlClient) { check(c===client && !c.closed) { "设备会话已改变，操作已取消" } }
    private fun requireClient(): ControlClient=client?.takeUnless { it.closed } ?: error("请先连接声卡")
    private fun owner(): ControlClient=requireClient().also { check(it.owner) { "当前为只读连接，另一客户端正在管理" } }
    private fun capability(name: String) { check(state.value.capabilities.flag(name)) { "固件未声明支持此功能：$name" } }
    fun command(op: String,args: Obj=emptyMap())=runOperation("发送操作") {
        val c=owner()
        when(op) {
            "USB_HOST_KEY" -> { capability("host_volume_keys_supported");check(args.text("key") in (state.value.capabilities["host_control_keys"] as? List<*> ?: emptyList<Any>())) { "固件未声明此 Host 按键" } }
            "SET_INTERNAL_VOLUME" -> { capability("internal_volume_control_supported");require(args.number("volume_percent",-1) in 0..100 && args["mute"] is Boolean) { "内部音量参数无效" } }
            "USB_SET_CAPTURE_VOLUME" -> { capability("capture_volume_supported");require(args.number("volume_q8",1) in -15360..0 && args["mute"] is Boolean) { "板端输入增益参数无效" } }
            "IDENTIFY" -> { capability("indicator_configuration_supported");require(args.number("seconds") in 1..30) { "识别时间须为 1–30 秒" } }
            else -> error("当前界面不支持此操作：$op")
        }
        c.request(op,args);ensureCurrent(c);refresh(c)
        message(if(op=="USB_HOST_KEY") "按键已发送，Host 响应未验证" else "操作已受理，已刷新板端状态")
    }
    fun setUsb(start: Boolean)=runOperation(if(start) "启动 USB 模拟" else "停止 USB 模拟") { val c=owner();if(!start) { stopCaptureCore();stopPlaybackCore() };usbCore(c,start);refresh(c) }
    private suspend fun usbCore(c: ControlClient,start: Boolean) { capability("usb_emulation_control");refresh(c);val rev=state.value.info.obj("usb_emulation").text("revision");c.request(if(start) "USB_EMULATION_START" else "USB_EMULATION_STOP",mapOf("expected_emulation_revision" to rev));repeat(20) { delay(100);ensureCurrent(c);refresh(c);if(state.value.usbState==(if(start) "RUNNING" else "STOPPED")) return };error("USB 状态过渡未完成，请刷新") }
    fun togglePlayback()=runOperation("切换监听") { if(playback!=null) stopPlaybackCore() else startPlaybackCore() }
    private fun startPlaybackCore() { val c=owner();refresh(c);check(state.value.transaction.isBlank()) { "请先完成配置事务" };check("playback" in (state.value.capabilities["directions"] as? List<*> ?: emptyList<Any>())) { "固件未声明播放能力" }
        val g=generation.get();val playId=playbackSerial.incrementAndGet()
        try {
        foreground(true,capture!=null)
        val listener=AudioManager.OnAudioFocusChangeListener { value -> if(value<0) { scope.launch { if(g==generation.get() && playId==playbackSerial.get() && c===client) { stopPlaybackCore();change { it.copy(playback="被系统暂停，请手动恢复") } } } } }
        val result=if(Build.VERSION.SDK_INT>=26) { AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN).setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build()).setOnAudioFocusChangeListener(listener).build().also { focus=it }.let { audio.requestAudioFocus(it) } } else { @Suppress("DEPRECATION") audio.requestAudioFocus(listener,AudioManager.STREAM_MUSIC,AudioManager.AUDIOFOCUS_GAIN) }
        check(result==AudioManager.AUDIOFOCUS_REQUEST_GRANTED) { "系统未授予音频焦点" }
        lateinit var player: Playback
        player=Playback(c,sessionNetwork,state.value.bufferLimit,{ text->if(g==generation.get() && playback===player) change { it.copy(playback=text) } },{ e -> scope.launch { if(g==generation.get() && playback===player) { stopPlaybackCore();change { it.copy(error="播放中断：${e.message}") } } } });playback=player
        player.gain=state.value.gain;player.mute=state.value.muted;player.start(state.value.info,state.value.ports[1],state.value.ports[0]);ensureCurrent(c);change { it.copy(playing=true) }
        } catch(e: Exception) { stopPlaybackCore();throw e }
    }
    fun startCapture()=runOperation("启用麦克风") { val c=owner();check(state.value.transaction.isBlank()) { "请先完成配置事务" };check(context.checkSelfPermission(android.Manifest.permission.RECORD_AUDIO)==android.content.pm.PackageManager.PERMISSION_GRANTED) { "麦克风权限未开启" };check(state.value.capabilities.flag("capture_supported")) { "当前 USB 配置或固件不支持麦克风" };if(capture!=null) return@runOperation
        val g=generation.get()
        try { foreground(playback!=null,true);refresh(c)
        lateinit var mic: Capture
        mic=Capture(c,sessionNetwork) { e->scope.launch { if(g==generation.get() && capture===mic) { stopCaptureCore();change { it.copy(error="采集中断：${e.message}") } } } };capture=mic
        mic.gain=state.value.captureGain;mic.mute=state.value.captureMuted;mic.start(state.value.info,state.value.ports[3],state.value.ports[2]);ensureCurrent(c);change { it.copy(capturing=true,capture="采集中") }
        } catch(e: Exception) { stopCaptureCore();throw e }
    }
    fun stopCapture() { scope.launch { stopCaptureCore() } }
    private fun stopPlaybackCore(notify: Boolean=true) { playbackSerial.incrementAndGet();val p=playback;playback=null;runCatching { p?.close() };change { it.copy(playing=false,playback="未启用",buffer=0.0) };runCatching { p?.stopRemote() };if(Build.VERSION.SDK_INT>=26) focus?.let { runCatching { audio.abandonAudioFocusRequest(it) } };focus=null;if(notify) syncForeground() }
    private fun stopCaptureCore(notify: Boolean=true) { val mic=capture;capture=null;runCatching { mic?.close() };change { it.copy(capturing=false,capture="未启用",peak=0f) };runCatching { mic?.stopRemote() };if(notify) syncForeground() }
    fun stopAll() { scope.launch { stopCaptureCore();stopPlaybackCore() } }
    fun unplugged() { if(state.value.pauseUnplug && playback!=null) scope.launch { stopPlaybackCore();message("耳机已拔出，监听已暂停") } }
    private fun sample() { val p=playback;val mic=capture;val max=audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
        change { s->s.copy(packets=p?.packets ?: s.packets,invalid=p?.invalid ?: s.invalid,missing=p?.missing ?: s.missing,dropped=p?.dropped ?: s.dropped,underruns=p?.underruns ?: s.underruns,buffer=p?.bufferMs ?: s.buffer,history=if(p!=null) (s.history+p.bufferMs.toFloat()).takeLast(240) else s.history,output=p?.actualRoute ?: s.output,format=p?.format?.label ?: s.format,input=mic?.actualRoute ?: s.input,captureFormat=mic?.format?.let { "采集：${it.rate} Hz / 16-bit；发送：${it.label}" } ?: s.captureFormat,peak=mic?.peak ?: s.peak,sent=mic?.packets ?: s.sent,hostActive=mic?.hostActive ?: false,mediaVolume=if(max>0) audio.getStreamVolume(AudioManager.STREAM_MUSIC)*100/max else 0,actualPorts=if(p!=null || mic!=null) "播放 板 ${p?.boardPort ?: "—"} / 手机 ${p?.localPort ?: "—"}\n输入 板 ${mic?.boardPort ?: "—"} / 手机 ${mic?.localPort ?: "—"}" else "尚未协商") }
    }
    fun gain(value: Float) { require(value.isFinite() && value in 0f..1f);playback?.gain=value;change { it.copy(gain=value) } }
    fun mute(value: Boolean) { playback?.mute=value;change { it.copy(muted=value) } }
    fun captureGain(value: Float) { require(value.isFinite() && value in 0f..1f);capture?.gain=value;change { it.copy(captureGain=value) } }
    fun captureMute(value: Boolean) { capture?.mute=value;change { it.copy(captureMuted=value) } }
    fun buffer(value: Int) { require(value in 4..100);change { it.copy(bufferLimit=value) } }
    fun applyBuffer()=runOperation("应用缓冲配置") { val was=playback!=null;stopPlaybackCore();if(was) startPlaybackCore();message("软件缓冲上限已应用") }
    fun internalVolume(value: Int) { require(value in 0..100);change { it.copy(internalVolume=value) } }
    fun commitInternal(mute: Boolean=state.value.internalMute) { change { it.copy(internalMute=mute) };command("SET_INTERNAL_VOLUME",mapOf("volume_percent" to state.value.internalVolume,"mute" to mute)) }
    fun setting(key: String,value: Boolean) { prefs.edit().putBoolean(key,value).apply();change { when(key) { "background"->it.copy(background=value);"reconnect"->it.copy(reconnect=value);"recent"->it.copy(connectRecent=value);"unplug"->it.copy(pauseUnplug=value);else->it } } }
    fun ports(values: List<Int>) { ConfigValidation.ports(values);change { it.copy(ports=values.toList()) };message("端口策略已更新，重新启用音频后生效") }
    fun saveUsb(candidate: Obj)=runOperation("保存 USB 配置") {
        val c=owner();capability("usb_configuration")
        check(state.value.transaction.isBlank()) { "请先查询或回滚未完成事务" }
        ConfigValidation.usb(candidate,state.value.capabilities)
        val running=state.value.usbState=="RUNNING";val listening=playback!=null
        stopCaptureCore();stopPlaybackCore();if(running) usbCore(c,false);refresh(c,true)
        val revision=state.value.config.text("config_revision")
        val usbRev=state.value.info.obj("usb_emulation").text("revision")
        val args=mapOf("candidate" to mapOf("usb" to candidate.toMap()),"expected_emulation_revision" to usbRev)
        c.request("VALIDATE_CONFIG",args,revision)
        val prepared=c.request("PREPARE_CONFIG",args,revision);ensureCurrent(c)
        journal(newRecord(c,prepared,"usb","",usbRev))
        val transactionArgs=mapOf("transaction_id" to state.value.transaction,"expected_emulation_revision" to usbRev)
        journalPhase("APPLYING")
        c.request("APPLY_CONFIG",transactionArgs);ensureCurrent(c);journalPhase("APPLIED")
        journalPhase("CONFIRMING")
        c.request("CONFIRM_CONFIG",transactionArgs);ensureCurrent(c)
        verifyFinalTransaction(c,"COMMITTED")
        if(running) usbCore(c,true)
        if(listening) startPlaybackCore()
        message("USB 配置已确认保存并读回；麦克风保持关闭")
    }

    fun prepareNetwork(candidate: Obj)=runOperation("试用网络配置") {
        val c=owner();capability("network_configuration")
        check(state.value.transaction.isBlank()) { "请先处理未完成事务" }
        ConfigValidation.network(candidate,state.value.config.obj("network"))
        stopCaptureCore();stopPlaybackCore();if(state.value.usbState=="RUNNING") usbCore(c,false);refresh(c,true)
        val revision=state.value.config.text("config_revision")
        val args=mapOf("candidate" to mapOf("network" to candidate.toMap()),"expected_emulation_revision" to state.value.info.obj("usb_emulation").text("revision"))
        c.request("VALIDATE_CONFIG",args,revision)
        val prepared=c.request("PREPARE_CONFIG",args,revision);ensureCurrent(c)
        journal(newRecord(c,prepared,"network",candidate.text("ip",if(candidate.text("mode")=="dhcp") "DHCP" else ""),""))
        journalPhase("APPLYING")
        try {
            c.request("APPLY_CONFIG",mapOf("transaction_id" to state.value.transaction));ensureCurrent(c)
            journalPhase("RECONNECT_REQUIRED")
        } catch(e: BoardError) {
            journalPhase("PREPARED")
            throw e
        } catch(e: Exception) {
            journalPhase("UNKNOWN")
            log("网络应用响应未收到，结果待查询：${e.message}")
        }
        intentionalDisconnect=true
        disconnectCore()
        message("网络应用结果待核实。可直接广播查询，或搜索并连接同 ID 声卡；未确认时板端按期限回滚。")
    }

    private fun newRecord(c: ControlClient, prepared: Obj, kind: String, candidateAddress: String, usbRevision: String): TransactionRecord {
        val id=prepared.text("transaction_id")
        require(id.matches(Regex("[0-9a-f]{32}"))) { "板端事务 ID 无效" }
        return TransactionRecord(id,c.deviceId,c.boot.toULong().toString(),state.value.config.text("config_revision"),kind,
            c.address,candidateAddress,state.value.networks.getOrNull(state.value.selected)?.address ?: "",
            "PREPARED",usbRevision,System.currentTimeMillis(),prepared.number("confirm_timeout_seconds",30))
    }

    private fun journal(record: TransactionRecord?) {
        val edit=prefs.edit().putString("transaction",record?.id ?: "").putString("transaction_device",record?.device ?: "")
            .putString("phase",record?.phase ?: "").putString("usb_revision",record?.usbRevision ?: "")
        if(record==null) edit.remove("transaction_record") else edit.putString("transaction_record",record.encode())
        check(edit.commit()) { "无法持久化事务恢复信息，操作已停止" }
        transactionRecord=record;transactionVerified=false
        change { it.copy(transaction=record?.id ?: "",transactionDevice=record?.device ?: "",transactionPhase=record?.phase ?: "",
            pendingUsbRevision=record?.usbRevision ?: "",transactionKind=record?.kind ?: "",transactionOriginalAddress=record?.originalAddress ?: "",
            transactionCandidateAddress=record?.candidateAddress ?: "",transactionTimeoutSeconds=record?.timeoutSeconds ?: 0) }
    }

    private fun journalPhase(phase: String) { transactionRecord?.let { journal(it.copy(phase=phase,recordedAtMillis=System.currentTimeMillis())) } }

    private fun transactionResult(c: ControlClient): Obj {
        val s=state.value;check(s.transaction.isNotBlank()) { "没有待处理事务" }
        require(c.deviceId==s.transactionDevice) { "必须连接原事务设备" }
        transactionRecord?.verifyIdentity(c.deviceId,c.boot.toULong().toString())
        val result=c.request("GET_OPERATION",mapOf("transaction_id" to s.transaction));ensureCurrent(c)
        require(result.text("transaction_id")==s.transaction && result.text("device_id")==c.deviceId && result.text("boot_id")==c.boot.toULong().toString()) { "事务回复身份不匹配" }
        return result
    }

    private fun verifyFinalTransaction(c: ControlClient, expectedStage: String) {
        val result=transactionResult(c)
        check(result.text("stage")==expectedStage) { "事务结果尚未确认：${result.text("stage")}" }
        refresh(c,true)
        require(state.value.config.text("config_revision")==result.text("config_revision")) { "配置读回版本不匹配，请重新查询" }
        if(expectedStage=="COMMITTED") transactionRecord?.revision?.toULongOrNull()?.let { previous ->
            require(state.value.config.text("config_revision").toULong()>previous) { "提交版本未前进，请重新查询" }
        }
        journal(null)
    }

    fun resolveTransaction(confirm: Boolean)=runOperation(if(confirm) "确认配置" else "回滚配置") {
        if(client==null || client?.closed==true) { recoverNetworkTransaction(confirm);return@runOperation }
        val c=owner();val result=transactionResult(c)
        if(confirm) check(result.text("stage")=="APPLIED") { "事务尚未应用，不能确认" }
        else if(result.text("stage")=="ROLLED_BACK") { verifyFinalTransaction(c,"ROLLED_BACK");message("事务已回滚，已读回保存配置");return@runOperation }
        val args=mutableMapOf<String,Any?>("transaction_id" to state.value.transaction)
        if(state.value.pendingUsbRevision.isNotBlank()) args["expected_emulation_revision"]=state.value.pendingUsbRevision
        journalPhase(if(confirm) "CONFIRMING" else "ROLLING_BACK")
        c.request(if(confirm) "CONFIRM_CONFIG" else "ROLLBACK_CONFIG",args);ensureCurrent(c)
        verifyFinalTransaction(c,if(confirm) "COMMITTED" else "ROLLED_BACK")
        message("已确认事务结果并读回保存配置")
    }

    fun queryTransaction()=runOperation("查询事务") {
        val c=client?.takeUnless { it.closed }
        if(c==null) { recoverNetworkTransaction(null);return@runOperation }
        val record=transactionRecord
        if(record!=null && record.device==c.deviceId && record.boot.isNotBlank() && record.boot!=c.boot.toULong().toString()) {
            // Firmware keeps pending transactions only in RAM. A new boot has no
            // remaining old transaction; read committed state before retiring its log.
            refresh(c,true);journal(null);message("开发板已重启，原临时事务已结束；已读回当前保存配置，请核对。");return@runOperation
        }
        val result=transactionResult(c);val stage=result.text("stage")
        if(stage in listOf("COMMITTED","ROLLED_BACK")) verifyFinalTransaction(c,stage)
        else { refresh(c,true);journalPhase(stage);transactionVerified=stage=="APPLIED" }
        message("事务阶段：$stage\n当前地址：${state.value.info.obj("network").text("ip",state.value.address)}\n配置版本：${state.value.config.text("config_revision")}")
    }

    private fun recoverNetworkTransaction(confirm: Boolean?) {
        val record=transactionRecord ?: error("此旧事务缺少广播恢复日志，请连接原设备后查询")
        check(record.kind=="network") { "USB 事务需要连接原设备后查询" }
        val lan=state.value.networks.getOrNull(state.value.selected) ?: error("请先选择原局域网")
        check(record.localAddress==lan.address) { "请选择原事务使用的局域网地址：${record.localAddress}" }
        val wifi=context.applicationContext.getSystemService(WifiManager::class.java)
        val lock=wifi.createMulticastLock("SoundConvert recovery")
        try {
            lock.acquire()
            val g=generation.get()
            val recovery=NetworkRecovery({ socket -> lan.network.bindSocket(socket) }, { g!=generation.get() })
            var result=recovery.exchange(record.device)
            record.verifyIdentity(result.device,result.boot.toULong().toString())
            require(result.transaction==record.id) { "板端当前事务与恢复日志不匹配，请连接原设备核对保存配置" }
            if(confirm!=null) {
                check(!confirm || result.stage=="APPLIED") { "原事务尚未应用，不能确认" }
                journalPhase(if(confirm) "CONFIRMING" else "ROLLING_BACK")
                result=recovery.exchange(record.device,result,confirm,record.id)
                record.verifyIdentity(result.device,result.boot.toULong().toString())
                require(result.transaction==record.id) { "恢复操作回复事务不匹配" }
            }
            check(g==generation.get()) { "恢复会话已取消，结果请重新查询" }
            val stage=result.stage
            if(stage=="COMMITTED") require(result.revision.toULong()>record.revision.toULong()) { "提交版本未前进，保留恢复日志" }
            change { it.copy(address=result.address,transactionPhase=stage) }
            if(stage in listOf("COMMITTED","ROLLED_BACK")) journal(null) else { journalPhase(stage);transactionVerified=stage=="APPLIED" }
            message("广播核实事务：$stage\n设备：${result.device}\n地址：${result.address}\n配置版本：${result.revision.toULong()}。重新连接后可读取完整配置。")
        } finally { if(lock.isHeld) lock.release() }
    }
    private fun lostConnection(expected: ControlClient?=client) {
        if(expected==null || client!==expected) return
        val s=state.value;val network=sessionNetwork;val port=sessionPort
        val localAddress=s.networks.getOrNull(s.selected)?.address
        log("控制连接中断");disconnectCore()
        change { it.copy(error="连接已中断，可重新查找同一声卡") }
        if(intentionalDisconnect || !s.reconnect || s.transaction.isNotBlank()) return
        reconnectJob?.cancel()
        reconnectJob=scope.launch {
            for(wait in listOf(1000L,2000L,4000L,8000L,15000L)) {
                delay(wait)
                val lan=state.value.networks.getOrNull(state.value.selected)
                if(intentionalDisconnect || lan?.network!=network || lan?.address!=localAddress || !state.value.reconnect) break
                val g=generation.get();var candidate: ControlClient?=null
                try {
                    val c=ControlClient(s.address,port,network,s.deviceId) { openingClient -> opening=openingClient;if(g!=generation.get()) openingClient.close() }
                    candidate=c
                    opening=null
                    if(intentionalDisconnect || g!=generation.get() || !isActive) { candidate.close();break }
                    client=candidate;sessionNetwork=network;sessionPort=port
                    refresh(candidate,true)
                    change { it.copy(connected=true,owner=c.owner,error="",message="已重连同一声卡；音频需手动开启") }
                    syncForeground();break
                } catch(e: Exception) {
                    candidate?.close();opening?.close();opening=null
                    if(client===candidate) { client=null;sessionNetwork=null }
                    if(!isActive) throw CancellationException("重连已取消",e)
                    log("重连未完成：${e.message}")
                }
            }
        }
    }
    @Synchronized fun disconnect() {
        intentionalDisconnect=true;reconnectJob?.cancel();generation.incrementAndGet();operationSerial.incrementAndGet()
        operation?.cancel();opening?.close();client?.close();cancelDiscovery()
        change { it.copy(busy="正在断开连接") }
        scope.launch { try { disconnectCore() } finally { change { it.copy(busy="") } } }
    }
    private fun disconnectCore() {
        generation.incrementAndGet();opening?.close();opening=null
        stopCaptureCore(false);stopPlaybackCore(false);client?.close();client=null;sessionNetwork=null
        transactionVerified=false
        change { it.copy(connected=false,owner=false,playing=false,capturing=false,playback="未启用",capture="未启用",name="尚未连接声卡",info=emptyMap(),config=emptyMap(),capabilities=emptyMap()) }
        runCatching { idle() }
    }
    fun onHidden() { if(!state.value.background) disconnect() }
    fun demo(enable: Boolean) { if(state.value.transaction.isNotBlank() || state.value.busy.isNotBlank()) { message("请先处理当前操作或配置事务");return };intentionalDisconnect=true;reconnectJob?.cancel();scope.launch { disconnectCore();change { if(enable) it.copy(demo=true,name="W5500-EVB-Pico2",address="192.168.0.22",deviceId="aa360000000000000000000000006df8",firmware="0.12.12 · 示例",playback="演示：监听中",capture="未启用",output="有线耳机 · 示例",format="48 kHz / 16-bit / 2 声道",packets=48212,buffer=21.4,history=List(60) { n->(21+4*kotlin.math.sin(n.toDouble())).toFloat() }) else it.copy(demo=false,name="尚未连接声卡",address="",deviceId="",firmware="",playback="未启用",packets=0,buffer=0.0,history=emptyList(),output="系统默认输出",format="等待音源") } } }
    fun report(): String=Json.encode(mapOf("client" to "0.1.0-dev","device_id" to state.value.deviceId,"address" to state.value.address,"demo" to state.value.demo,"info" to state.value.info,"stats" to state.value.stats,"valid_packets" to state.value.packets,"invalid_packets" to state.value.invalid,"missing_frames" to state.value.missing,"discarded_frames" to state.value.dropped,"buffer_ms" to state.value.buffer,"ports" to state.value.actualPorts,"log" to state.value.log))
    fun close() { intentionalDisconnect=true;generation.incrementAndGet();operationSerial.incrementAndGet();cancelDiscovery();opening?.close();client?.close();playback?.close();capture?.close();scope.cancel();dispatcher.close();runCatching { manager.unregisterNetworkCallback(callback) };if(Build.VERSION.SDK_INT>=26) focus?.let { runCatching { audio.abandonAudioFocusRequest(it) } } }
}
