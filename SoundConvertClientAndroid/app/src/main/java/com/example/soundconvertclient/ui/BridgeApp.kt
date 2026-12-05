@file:OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class, androidx.compose.ui.ExperimentalComposeUiApi::class)
package com.example.soundconvertclient.ui

import android.content.Intent
import android.media.AudioManager
import android.provider.Settings
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.*
import androidx.compose.ui.*
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.platform.testTag
import com.example.soundconvertclient.R
import com.example.soundconvertclient.protocol.*
import com.example.soundconvertclient.session.*
import kotlin.math.log10

private val Blue=Color(0xFF0958D9)
private val Green=Color(0xFF18794E)
private val Red=Color(0xFFBE123C)
private val Muted=Color(0xFF667085)
private val Border=Color(0xFFDFE6EF)
private val titles=mapOf("workbench" to "USB 音频桥接","device" to "声卡","diagnostics" to "诊断","settings" to "设置","playback" to "声音监听","input" to "麦克风输入","usb" to "USB 声卡配置","network" to "网络配置","firmware" to "固件维护","recovery" to "状态与恢复","logs" to "运行日志","ports" to "UDP 音频端口","about" to "关于")
private val roots=listOf("workbench","device","diagnostics","settings")
private fun usbLabel(state: String)=when(state) { "RUNNING"->"运行中";"STOPPED"->"已停止";"STARTING"->"启动中";"STOPPING"->"停止中";"FAULT"->"故障";else->"尚未读取" }

@Composable fun BridgeApp(c: BridgeController,requestMic: ()->Unit,requestLan: ((()->Unit))->Unit,notify: ()->Unit,chooseFirmware: ()->Unit,export: ()->Unit,exit: ()->Unit) {
    val s by c.state.collectAsState()
    var route by rememberSaveable { mutableStateOf("workbench") }
    var tab by rememberSaveable { mutableStateOf("workbench") }
    var manual by rememberSaveable { mutableStateOf(false) }
    var confirm by remember { mutableStateOf<Pair<String,()->Unit>?>(null) }
    val saved=rememberSaveableStateHolder()
    fun go(page: String) { route=page;if(page in roots) tab=page }
    BackHandler(route !in roots) { route=tab }
    Scaffold(modifier=Modifier.fillMaxSize().semantics { testTagsAsResourceId=true },containerColor=MaterialTheme.colorScheme.background,
        topBar={ Surface(color=Color.White,shadowElevation=0.dp) { Column(Modifier.statusBarsPadding()) {
            Row(Modifier.fillMaxWidth().padding(horizontal=16.dp,vertical=8.dp).heightIn(min=48.dp),verticalAlignment=Alignment.CenterVertically,horizontalArrangement=Arrangement.spacedBy(8.dp)) {
                if(route !in roots) TextButton(onClick={ go(tab) },modifier=Modifier.testTag("navigation.back"),contentPadding=PaddingValues(0.dp)) { Text("返回") }
                else if(route=="workbench") Image(painterResource(R.drawable.app_icon),"应用图标",Modifier.size(28.dp))
                Text(titles[route] ?: "USB 音频桥接",fontSize=22.sp,fontWeight=FontWeight.Bold,modifier=Modifier.weight(1f))
                when(route) {
                    "workbench" -> TextButton(onClick={ go("device") }) { Text("设备") }
                    "device" -> TextButton(onClick={ manual=true },modifier=Modifier.testTag("device.manual")) { Text("手动连接") }
                    "diagnostics" -> TextButton(onClick=export,modifier=Modifier.testTag("diagnostics.export")) { Text("导出报告") }
                    "settings" -> TextButton(onClick={ go("about") }) { Text("关于") }
                    "playback" -> Badge(s.playback,s.playing)
                    "input" -> Badge(s.capture,s.capturing)
                }
            }; HorizontalDivider(color=Border)
        } } },
        bottomBar={ Surface(color=Color.White) { Column(Modifier.navigationBarsPadding()) {
            Surface(color=if(s.demo) Color(0xFFFFF7E6) else Color(0xFFECF3FF)) { Text(if(s.demo) "界面演示 · 示例数据 · 不连接或采集" else "${if(s.connected) "已连接 · ${s.role}" else "未连接"} · ${s.playback} · ${if(s.capturing) "麦克风采集中" else "输入关闭"}",fontSize=12.sp,color=if(s.demo) Color(0xFF9A6700) else Color(0xFF315580),modifier=Modifier.fillMaxWidth().padding(horizontal=16.dp,vertical=8.dp).testTag("session.status")) }
            Row(Modifier.fillMaxWidth().padding(horizontal=6.dp,vertical=6.dp),horizontalArrangement=Arrangement.spacedBy(4.dp)) {
                roots.forEach { page -> TextButton(onClick={ go(page) },modifier=Modifier.weight(1f).heightIn(min=52.dp).testTag("navigation.$page"),shape=RoundedCornerShape(10.dp),colors=ButtonDefaults.textButtonColors(containerColor=if(tab==page) Color(0xFFE8F1FF) else Color.White,contentColor=if(tab==page) Blue else Muted),contentPadding=PaddingValues(horizontal=2.dp,vertical=8.dp)) { Text(titles[page]?.takeIf { page!="workbench" } ?: "工作台",fontSize=13.sp,fontWeight=if(tab==page) FontWeight.Bold else FontWeight.Normal) } }
        } } } }
    ) { insets ->
        saved.SaveableStateProvider(route) {
            Column(Modifier.padding(insets).fillMaxSize().verticalScroll(rememberScrollState()).testTag("page.$route").padding(16.dp),verticalArrangement=Arrangement.spacedBy(14.dp)) {
                if(s.busy.isNotBlank()) { Notice(s.busy);LinearProgressIndicator(Modifier.fillMaxWidth());if(s.busy=="正在连接声卡") Action("取消连接","device.cancel") { c.cancelConnection() } }
                if(s.error.isNotBlank()) Notice(s.error,true)
                if(s.transaction.isNotBlank() && route!="network") { Notice("配置事务待处理 · ${s.transactionPhase}");Action("查询或恢复配置","transaction.recover") { go("network") } }
                if(s.demo) Notice("界面演示：数值为设计示例，设备操作已停用。")
                when(route) {
                    "workbench" -> Workbench(s,c,{ go(it) },requestMic,{ requestLan { c.discover() };go("device") })
                    "device" -> DevicePage(s,c,{ go(it) },{ requestLan { c.discover() } },{ ip,port,id->requestLan { c.connect(ip,port,id) } })
                    "playback" -> PlaybackPage(s,c,{ go(it) })
                    "input" -> InputPage(s,c,requestMic)
                    "diagnostics" -> DiagnosticsPage(s,c,{ go(it) })
                    "settings" -> SettingsPage(s,c,notify,{ go(it) },{ confirm="停止采集、监听和连接，并退出应用？" to exit })
                    "usb" -> UsbPage(s,c) { action -> confirm="保存将停止音频并重新枚举 USB 声卡。麦克风需要重新手动开启。" to action }
                    "network" -> NetworkPage(s,c,requestLan) { action -> confirm="试用网络配置将停止音频和 USB 模拟。请保留原地址；确认前可回滚，未确认时板端按期限恢复。" to action }
                    "firmware" -> FirmwarePage(chooseFirmware)
                    "recovery" -> RecoveryPage(s,{ go(it) })
                    "logs" -> LogsPage(s)
                    "ports" -> PortsPage(s,c)
                    "about" -> AboutPage()
                }
                Spacer(Modifier.height(8.dp))
            }
        }
    }
    if(manual) ManualDialog({ manual=false }) { ip,port -> requestLan { c.connect(ip,port) };manual=false }
    if(s.message.isNotBlank()) AlertDialog(onDismissRequest=c::clearError,title={ Text("操作反馈") },text={ Text(s.message,modifier=Modifier.verticalScroll(rememberScrollState())) },confirmButton={ TextButton(onClick=c::clearError) { Text("知道了") } })
    confirm?.let { (text,action) -> AlertDialog(onDismissRequest={ confirm=null },title={ Text("确认操作") },text={ Text(text) },confirmButton={ TextButton(onClick={ confirm=null;action() }) { Text("继续") } },dismissButton={ TextButton(onClick={ confirm=null }) { Text("取消") } }) }
}

@Composable private fun Section(title: String,caption: String?=null,content: @Composable ColumnScope.()->Unit) {
    Surface(shape=RoundedCornerShape(12.dp),color=Color.White,border=BorderStroke(1.dp,Border),modifier=Modifier.fillMaxWidth()) {
        Column(Modifier.padding(16.dp),verticalArrangement=Arrangement.spacedBy(12.dp)) { if(title.isNotBlank()) Text(title,fontSize=18.sp,fontWeight=FontWeight.Bold);if(caption!=null) Caption(caption);content() }
    }
}
@Composable private fun Caption(text: String) { Text(text,fontSize=13.sp,color=Muted) }
@Composable private fun Notice(text: String,error: Boolean=false) { Surface(color=if(error) Color(0xFFFFF0F3) else Color(0xFFE8F1FF),shape=RoundedCornerShape(8.dp)) { Text(text,fontSize=14.sp,color=if(error) Red else Color(0xFF315580),modifier=Modifier.fillMaxWidth().padding(12.dp)) } }
@Composable private fun Badge(text: String,good: Boolean=false) { Surface(color=if(good) Color(0xFFEAF7EF) else Color(0xFFF0F2F6),shape=RoundedCornerShape(5.dp)) { Text(text,color=if(good) Green else Muted,fontSize=12.sp,modifier=Modifier.padding(6.dp,4.dp)) } }
@Composable private fun Action(text: String,tag: String="",enabled: Boolean=true,danger: Boolean=false,secondary: Boolean=false,modifier: Modifier=Modifier,onClick: ()->Unit) {
    val colors=ButtonDefaults.buttonColors(containerColor=if(danger) Color(0xFFFFF2F5) else if(secondary) Color.White else Blue,contentColor=if(danger) Red else if(secondary) MaterialTheme.colorScheme.onSurface else Color.White)
    Button(onClick=onClick,enabled=enabled,shape=RoundedCornerShape(8.dp),colors=colors,border=if(danger || secondary) BorderStroke(1.dp,if(danger) Color(0xFFF1D8E0) else Border) else null,contentPadding=PaddingValues(12.dp),modifier=modifier.fillMaxWidth().heightIn(min=48.dp).testTag(tag)) { Text(text,fontSize=14.sp,fontWeight=FontWeight.SemiBold) }
}
@Composable private fun PairActions(a: String,b: String,aTag: String="",aEnabled: Boolean=true,aDanger: Boolean=false,onA: ()->Unit,onB: ()->Unit) { Row(horizontalArrangement=Arrangement.spacedBy(8.dp)) { Action(a,aTag,aEnabled,aDanger,modifier=Modifier.weight(1f),onClick=onA);Action(b,secondary=true,modifier=Modifier.weight(1f),onClick=onB) } }
@Composable private fun Line(label: String,value: String,accent: Boolean=false) { Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.spacedBy(12.dp),verticalAlignment=Alignment.CenterVertically) { Text(label,fontSize=14.sp,modifier=Modifier.weight(1f));Text(value,fontSize=14.sp,color=if(accent) Blue else Muted,modifier=Modifier.weight(.7f)) } }
@Composable private fun Toggle(label: String,value: Boolean,enabled: Boolean=true,caption: String?=null,onChange: (Boolean)->Unit) { Column { Row(Modifier.fillMaxWidth(),verticalAlignment=Alignment.CenterVertically,horizontalArrangement=Arrangement.spacedBy(8.dp)) { Text(label,modifier=Modifier.weight(1f),fontSize=15.sp);Switch(checked=value,onCheckedChange=onChange,enabled=enabled,modifier=Modifier.semantics { contentDescription=label;stateDescription=if(value) "开启" else "关闭" }) };if(caption!=null) Caption(caption) } }
@Composable private fun Level(label: String,value: Float,unit: String="%",enabled: Boolean=true,onValue: (Float)->Unit,onFinish: ()->Unit={}) { Column { Line(label,"${(value*100).toInt()}$unit");Slider(value=value,onValueChange=onValue,onValueChangeFinished=onFinish,enabled=enabled,modifier=Modifier.semantics { contentDescription=label }) } }
@Composable private fun Link(label: String,detail: String="",onClick: ()->Unit) { Column(Modifier.fillMaxWidth().clickable(onClick=onClick).padding(vertical=8.dp)) { Row(verticalAlignment=Alignment.CenterVertically,horizontalArrangement=Arrangement.spacedBy(8.dp)) { Text(label,fontSize=15.sp,modifier=Modifier.weight(1f));Text("进入",color=Blue,fontSize=13.sp) };if(detail.isNotBlank()) Caption(detail) } }

@Composable private fun Workbench(s: BridgeState,c: BridgeController,go: (String)->Unit,mic: ()->Unit,discover: ()->Unit) {
    Row(Modifier.fillMaxWidth(),verticalAlignment=Alignment.CenterVertically,horizontalArrangement=Arrangement.spacedBy(8.dp)) { Column(Modifier.weight(1f)) { Text(s.name,fontSize=18.sp,fontWeight=FontWeight.Bold);Caption(if(s.connected || s.demo) "${s.address} · ${s.networks.getOrNull(s.selected)?.label?.substringBefore('·') ?: "Wi-Fi"}" else "选择局域网，连接你的开发板") };if(s.connected) Badge(s.role,s.owner) }
    if(!s.connected && !s.demo) Section("让手机成为声卡控制台","监听 Host 声音，独立回传麦克风；同一局域网内使用。") { Action("查找声卡","workbench.discover",onClick=discover) }
    Section("声音监听","USB Host → 开发板 → 手机") { Badge(s.playback,s.playing || s.demo);Text(s.output,fontWeight=FontWeight.SemiBold);Caption(s.format);Line("手机媒体音量","${s.mediaVolume}%",true)
        PairActions(if(s.playing) "停止监听" else "开始监听","输出与稳定性","workbench.playback.toggle",s.writable,s.playing,{ c.togglePlayback() },{ go("playback") }) }
    Section("麦克风回传","手机麦克风 → 开发板 → USB Host") { Badge(s.capture,s.capturing);Caption(if(s.capturing) "${if(s.hostActive) "Host 正在读取" else "等待 Host 读取"}；可随时停止输入。" else "主动启用后才采集声音；监听不受影响。")
        PairActions(if(s.capturing) "停止输入" else "启用麦克风","输入设置","workbench.capture.toggle",s.writable,s.capturing,{ if(s.capturing) c.stopCapture() else mic() },{ go("input") }) }
    Section("Host 快捷控制") { val keys=listOf("上一曲" to "previous_track","播放 / 暂停" to "play_pause","下一曲" to "next_track","音量减" to "volume_down","静音键" to "mute","音量加" to "volume_up")
        keys.chunked(3).forEach { row->Row(horizontalArrangement=Arrangement.spacedBy(6.dp)) { row.forEach { (label,key)->Action(label,"host.$key",s.writable,secondary=true,modifier=Modifier.weight(1f)) { c.command("USB_HOST_KEY",mapOf("key" to key)) } } } }
        Caption("按键交给 USB Host，播放器状态未知。");HorizontalDivider(color=Border)
        Level("声卡内部音量",s.internalVolume/100f,enabled=s.writable,onValue={ c.internalVolume((it*100).toInt()) },onFinish={ c.commitInternal() });Toggle("内部静音",s.internalMute,s.writable) { c.commitInternal(it) }
    }
}

@Composable private fun DevicePage(s: BridgeState,c: BridgeController,go: (String)->Unit,discover: ()->Unit,connect: (String,Int,String)->Unit) {
    Section("搜索网络") { if(s.networks.isEmpty()) Notice("没有可用的 Wi-Fi 或有线局域网，请先连接网络。") else s.networks.forEachIndexed { index,lan->OutlinedButton(onClick={ c.selectNetwork(index) },modifier=Modifier.fillMaxWidth(),border=BorderStroke(1.dp,if(index==s.selected) Blue else Border),shape=RoundedCornerShape(8.dp)) { Text(lan.label+(if(index==s.selected) " · 已选" else "")) } }
        Caption("使用此网络进行发现、控制与音频传输。无需互联网。")
        Action(if(s.discovering) "取消搜索" else "搜索声卡","device.discover") { if(s.discovering) c.cancelDiscovery() else discover() };if(s.discovering) LinearProgressIndicator(Modifier.fillMaxWidth()) }
    Line("发现的设备","${s.devices.size} 个设备")
    if(s.devices.isEmpty()) Caption("搜索结果仅属于当前网络；也可在顶栏手动输入地址。")
    s.devices.forEach { d->Section(d.name) { Caption("${d.ip}:${d.port} · ${d.firmware}");Caption("ID  ${d.id}")
        Action(if(s.connected && s.deviceId==d.id) "断开连接" else "连接声卡","device.connect.${d.id}",enabled=s.busy.isEmpty(),danger=s.connected && s.deviceId==d.id) { if(s.connected && s.deviceId==d.id) c.disconnect() else connect(d.ip,d.port,d.id) }
    } }
    if(s.connected) Section(s.name) { Badge(s.role,s.owner);Line("地址",s.address);Caption("ID  ${s.deviceId}");if(!s.owner) Notice("另一客户端正在管理设备，可以查看状态，暂时不能修改或启动音频。")
        Action("刷新设备状态","device.refresh",secondary=true,onClick=c::refresh);Action("断开连接","device.disconnect",danger=true,onClick=c::disconnect) }
    Section("配置与维护") { Link("USB 声卡配置",usbLabel(s.usbState)) { go("usb") };HorizontalDivider(color=Border);Link("网络配置","试用、查询、确认与回滚") { go("network") };HorizontalDivider(color=Border);Link("固件维护","UF2 校验 · USB OTG") { go("firmware") };Link("状态与恢复","权限、只读、未完成事务") { go("recovery") } }
    Notice("连接按设备唯一 ID 核实身份。IP 改变后重新发现。")
}

@Composable private fun PlaybackPage(s: BridgeState,c: BridgeController,go: (String)->Unit) {
    val context=LocalContext.current
    Section("输出设备") { Text(s.output);Notice("源：${s.format}\n处理：源采样率 / Float / 2 声道\n硬件原生精度：系统未提供")
        Caption("使用系统默认媒体路由，可通过手机音量面板选择输出。")
        Action("系统音量与输出","playback.systemVolume",secondary=true) { (context.getSystemService(AudioManager::class.java)).adjustStreamVolume(AudioManager.STREAM_MUSIC,AudioManager.ADJUST_SAME,AudioManager.FLAG_SHOW_UI) }
        Action(if(s.playing) "停止监听" else "开始监听","playback.toggle",s.writable,s.playing) { c.togglePlayback() } }
    Section("本应用播放增益") { Level("本应用增益",s.gain,onValue=c::gain);Toggle("仅静音本应用",s.muted,onChange=c::mute);Line("手机媒体音量","${s.mediaVolume}% · 系统音量") }
    Section("稳定性","软件缓冲上限，不是端到端延迟。修改后应用生效。") {
        Row(horizontalArrangement=Arrangement.spacedBy(6.dp)) { listOf(20,40,80).forEach { n->OutlinedButton(onClick={ c.buffer(n) },shape=RoundedCornerShape(8.dp),border=BorderStroke(1.dp,if(s.bufferLimit==n) Blue else Border),colors=ButtonDefaults.outlinedButtonColors(containerColor=if(s.bufferLimit==n) Color(0xFFE8F1FF) else Color.White),contentPadding=PaddingValues(6.dp),modifier=Modifier.weight(1f).heightIn(min=54.dp)) { Text("$n ms\n${when(n) {20->"低延迟";40->"均衡";else->"高余量"}}",fontSize=13.sp) } } }
        Line("自定义上限","${s.bufferLimit} ms");Slider(s.bufferLimit.toFloat(),{ c.buffer(it.toInt()) },valueRange=4f..100f,steps=95,modifier=Modifier.testTag("playback.buffer"))
        Action("应用并重新开始监听","playback.apply",s.writable) { c.applyBuffer() }
        Caption("当前数据面：PCM；压缩、FEC 和漂移补偿尚待后续阶段。") }
    Section("运行概况") { Line("实际软件缓冲","%.1f ms".format(s.buffer));Line("输出欠载",s.underruns.toString());Line("永久缺帧",s.missing.toString());Link("详细诊断") { go("diagnostics") };Caption("声音处理与实验时钟模式尚未开放。") }
}

@Composable private fun InputPage(s: BridgeState,c: BridgeController,mic: ()->Unit) {
    Notice("手机麦克风 → 开发板 → USB Host\n${if(s.capturing) "当前正在采集；可随时停止输入。" else "麦克风默认关闭，仅在主动启用后采集。"}")
    Section("输入设备") { Text(s.input);Caption(s.captureFormat);Text(if(s.capturing) if(s.hostActive) "Host 正在读取麦克风" else "等待 Host 读取麦克风" else "尚未采集",color=if(s.capturing) Green else Muted)
        Action(if(s.capturing) "停止输入" else "启用麦克风","input.toggle",s.writable,s.capturing) { if(s.capturing) c.stopCapture() else mic() } }
    Section("输入电平") { val db=if(s.peak>0) "%.1f dBFS".format(20*log10(s.peak)) else "— dBFS";Line("当前峰值",db);LinearProgressIndicator(progress={ s.peak.coerceIn(0f,1f) },modifier=Modifier.fillMaxWidth());Caption("电平来自当前采集流，不保存录音。");Line("已发送音频包",s.sent.toString()) }
    Section("麦克风发送增益") { Level("App 发送增益",s.captureGain,onValue=c::captureGain);Toggle("发送静音",s.captureMuted,caption="发送静音仍在采集，停止输入才释放麦克风。",onChange=c::captureMute) }
    Section("USB 麦克风板端增益","Host 可改写，以板端读回为准。") { var db by rememberSaveable { mutableFloatStateOf(-9f) };Line("板端增益","${db.toInt()} dB");Slider(db,{ db=it },valueRange=-60f..0f,enabled=s.writable,onValueChangeFinished={ c.command("USB_SET_CAPTURE_VOLUME",mapOf("volume_q8" to (db*256).toInt(),"mute" to false)) });Action("刷新板端状态",secondary=true,enabled=s.connected,onClick=c::refresh);Caption("实际板端状态：${s.info.obj("capture").obj("volume").ifEmpty { s.info.obj("capture") }.let { Json.encode(it) }}") }
}

@Composable private fun DiagnosticsPage(s: BridgeState,c: BridgeController,go: (String)->Unit) {
    Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.SpaceBetween) { Badge(if(s.demo) "示例数据" else if(s.playing) "实时数据" else "会话快照",s.playing);Caption(if(s.connected) "当前连接" else "未连接 · 数据非实时") }
    Section("播放连续性") { Row { Metric("有效音频包",s.packets.toString(),Modifier.weight(1f));Metric("永久缺帧",s.missing.toString(),Modifier.weight(1f)) };Row { Metric("无效音频包",s.invalid.toString(),Modifier.weight(1f));Metric("输出欠载",s.underruns.toString(),Modifier.weight(1f)) };Line("超限 / 过期丢弃帧",s.dropped.toString()) }
    Section("缓冲水位") { Line("当前队列","%.1f ms".format(s.buffer),true);Chart(s.history,s.bufferLimit.toFloat());Caption("最近 60 秒 · 软件缓冲上限 ${s.bufferLimit} ms") }
    Section("时钟漂移") { Text("尚未测量",color=Muted);Caption("当前使用 Legacy 数据路径；无物理单向延迟或时钟辅助结果。") }
    Section("连接与输入") { Line("管理状态",if(s.connected) s.role else "未连接");Line("采集状态",s.capture);Line("Host 读取",if(s.hostActive) "正在读取" else "未确认");Caption(s.actualPorts);Action("刷新板端统计","diagnostics.refresh",s.connected,secondary=true) { c.refresh() };Link("运行日志","可筛选、导出；默认不含录音") { go("logs") };Link("输入 / 网络 / 板端状态") { go("recovery") } }
}
@Composable private fun Metric(label: String,value: String,modifier: Modifier) { Column(modifier.padding(vertical=4.dp)) { Text(value,fontSize=26.sp,fontWeight=FontWeight.Bold);Caption(label) } }
@Composable private fun Chart(values: List<Float>,max: Float) { if(values.size<2) { Box(Modifier.fillMaxWidth().height(96.dp),contentAlignment=Alignment.Center) { Caption("有有效音频数据后绘制趋势") } } else Canvas(Modifier.fillMaxWidth().height(100.dp).semantics { contentDescription="最近 60 秒的软件缓冲趋势" }) { for(i in 0..2) drawLine(Border,androidx.compose.ui.geometry.Offset(0f,size.height*i/2),androidx.compose.ui.geometry.Offset(size.width,size.height*i/2),1f);val path=Path();values.forEachIndexed { index,value->val x=size.width*index/(values.size-1);val y=size.height*(1-value.coerceIn(0f,max)/max);if(index==0) path.moveTo(x,y) else path.lineTo(x,y) };drawPath(path,Blue,style=androidx.compose.ui.graphics.drawscope.Stroke(2.dp.toPx())) } }

@Composable private fun SettingsPage(s: BridgeState,c: BridgeController,notify: ()->Unit,go: (String)->Unit,exit: ()->Unit) {
    Section("运行与连接") { Toggle("后台继续已启动音频",s.background,caption="前台通知持续展示监听和采集状态。") { c.setting("background",it) };HorizontalDivider(color=Border);Toggle("意外断链后自动重连",s.reconnect,caption="仅重连同一设备；手动断开停止重连。") { c.setting("reconnect",it) };HorizontalDivider(color=Border);Toggle("打开 App 连接最近设备",s.connectRecent,caption="不会自动开启麦克风。") { c.setting("recent",it) } }
    Section("监听与通知") { Toggle("拔下耳机暂停监听",s.pauseUnplug) { c.setting("unplug",it) };Action("允许运行状态通知","settings.notifications",secondary=true,onClick=notify);Link("UDP 音频端口",s.actualPorts) { go("ports") } }
    Section("应用") { Link("运行日志") { go("logs") };Link("更新日志与许可证") { go("about") };Toggle("界面演示",s.demo,caption="示例数据；会断开真实连接，不连接设备或采集。") { c.demo(it) } }
    Notice("返回桌面可继续当前音频。“停止并退出”会关闭采集、输出、连接和后台服务。")
    Action("停止并退出","settings.exit",danger=true,onClick=exit)
}

private val playbackFormats=listOf("48k / 16" to 0,"96k / 24" to 1,"44.1k / 16" to 2,"44.1k / 24" to 3,"48k / 24" to 4,"88.2k / 16" to 5,"88.2k / 24" to 6,"96k / 16" to 7,"176.4k / 16" to 8,"192k / 16" to 9)
private val inputFormats=listOf("48k / 16" to 0,"16k / 16" to 1,"8k / 16" to 2,"32k / 16" to 3,"44.1k / 16" to 4,"96k / 16" to 5,"48k / 24" to 6,"44.1k / 24" to 7,"96k / 24" to 8)
@Composable private fun UsbPage(s: BridgeState,c: BridgeController,confirm: (()->Unit)->Unit) {
    val usb=s.config.obj("usb")
    var name by rememberSaveable(s.deviceId,usb.text("product_name")) { mutableStateOf(usb.text("product_name","我的 USB 声卡")) }
    var profile by rememberSaveable(s.deviceId,usb.text("device_profile")) { mutableStateOf(usb.text("device_profile","desktop_speaker")) }
    var compatible by rememberSaveable { mutableStateOf(usb.flag("hid_consumer_compat")) }
    var mask by rememberSaveable { mutableIntStateOf(usb.number("formats_mask",1)) }
    var captureMask by rememberSaveable { mutableIntStateOf(usb.number("capture_formats_mask",1)) }
    var indicator by rememberSaveable { mutableStateOf(usb.text("indicator_mode","auto")) }
    var expanded by rememberSaveable { mutableStateOf("") }
    Section("USB 模拟") { Badge(usbLabel(s.usbState),s.usbState=="RUNNING");PairActions(if(s.usbState=="RUNNING") "停止模拟" else "开始模拟","刷新状态","usb.toggle",s.writable,s.usbState=="RUNNING",{ c.setUsb(s.usbState!="RUNNING") },c::refresh) }
    Section("USB 设备类型") { val profiles=listOf("音箱" to "desktop_speaker","通用音箱" to "speaker","耳机" to "headphones","耳麦" to "headset")
        profiles.chunked(2).forEach { row->Row(horizontalArrangement=Arrangement.spacedBy(8.dp)) { row.forEach { (label,key)->OutlinedButton(onClick={ profile=key },enabled=s.writable,shape=RoundedCornerShape(8.dp),border=BorderStroke(1.dp,if(profile==key) Blue else Border),colors=ButtonDefaults.outlinedButtonColors(containerColor=if(profile==key) Color(0xFFE8F1FF) else Color.White),modifier=Modifier.weight(1f).heightIn(min=64.dp)) { Column { Text(label+(if(profile==key) " · 已选" else ""));Text(if(key=="headphones") "仅播放" else "播放及麦克风",fontSize=12.sp,color=Muted) } } } } }
        OutlinedTextField(name,{ name=it },label={ Text("声卡名称") },modifier=Modifier.fillMaxWidth().testTag("usb.name"),enabled=s.writable,singleLine=false,supportingText={ Text("${name.toByteArray().size} UTF-8 字节；保存前由板端校验") })
        Toggle("Windows 兼容模式",compatible,s.writable) { compatible=it }
    }
    Section("格式与指示灯") { Link("双声道播放格式","已选 ${Integer.bitCount(mask)} 种") { expanded=if(expanded=="playback") "" else "playback" }
        if(expanded=="playback") Formats(playbackFormats,mask,s.writable) { mask=it }
        HorizontalDivider(color=Border);Link("单声道麦克风格式",if(profile=="headphones") "当前类型仅播放" else "已选 ${Integer.bitCount(captureMask)} 种") { expanded=if(expanded=="input") "" else "input" }
        if(expanded=="input") Formats(inputFormats,captureMask,s.writable && profile!="headphones") { captureMask=it }
        HorizontalDivider(color=Border);Text("LD2 指示灯模式");listOf("auto" to "自动（推荐）","off" to "常灭","on" to "常亮","breathe" to "持续呼吸","blink" to "持续闪烁").forEach { (key,label)->Row(Modifier.clickable(s.writable) { indicator=key },verticalAlignment=Alignment.CenterVertically) { RadioButton(indicator==key,{ indicator=key },enabled=s.writable);Text(label) } }
        Action("闪灯识别（5 秒）","usb.identify",s.writable,secondary=true) { c.command("IDENTIFY",mapOf("seconds" to 5)) }
    }
    Notice("保存将停止当前音频并重新枚举声卡。草稿、已保存配置和当前枚举状态分别记录。")
    Caption("当前枚举：${s.info.obj("usb").text("active_device_profile","未知")} · ${s.info.obj("usb").obj("format").let { if(it.isEmpty()) "尚未读取" else Json.encode(it) }}")
    Action("保存声卡配置","usb.save",s.writable && name.isNotBlank() && mask!=0 && (captureMask!=0 || profile=="headphones")) { confirm { c.saveUsb(mapOf("product_name" to name.trim(),"playback_name" to name.trim(),"device_profile" to profile,"hid_consumer_compat" to compatible,"formats_mask" to mask,"capture_formats_mask" to captureMask,"indicator_mode" to indicator)) } }
}
@Composable private fun Formats(items: List<Pair<String,Int>>,mask: Int,enabled: Boolean,onChange: (Int)->Unit) { items.forEach { (label,bit)->Row(Modifier.fillMaxWidth(),verticalAlignment=Alignment.CenterVertically) { Checkbox(mask and (1 shl bit)!=0,{ onChange(mask xor (1 shl bit)) },enabled=enabled);Text(label,fontSize=14.sp) } } }

@Composable private fun NetworkPage(s: BridgeState,c: BridgeController,requestLan: ((()->Unit))->Unit,confirm: (()->Unit)->Unit) {
    val current=s.config.obj("network");var static by rememberSaveable { mutableStateOf(current.text("mode")=="static") }
    var ip by rememberSaveable { mutableStateOf(current.text("ip",s.address)) };var prefix by rememberSaveable { mutableStateOf(current.number("prefix_length",24).toString()) };var gateway by rememberSaveable { mutableStateOf(current.text("gateway","192.168.0.1")) };var dns by rememberSaveable { mutableStateOf(current.text("dns","192.168.0.1")) }
    Notice(if(s.transaction.isNotBlank()) "配置未提交 · ${s.transactionPhase}\n离开页面不暂停板端回滚期限。" else "网络配置使用试用、核实、确认流程；连接中断不能代表已保存。")
    Section("地址获取方式") { Row(horizontalArrangement=Arrangement.spacedBy(8.dp)) { Action("DHCP",secondary=static,enabled=s.writable && s.transaction.isBlank(),modifier=Modifier.weight(1f)) { static=false };Action("静态 IPv4",secondary=!static,enabled=s.writable && s.transaction.isBlank(),modifier=Modifier.weight(1f)) { static=true } }
        if(static) { listOf("IPv4 地址" to ip,"前缀长度" to prefix,"网关" to gateway,"DNS" to dns).forEachIndexed { index,(label,value)->OutlinedTextField(value,{ when(index) {0->ip=it;1->prefix=it;2->gateway=it;else->dns=it} },label={ Text(label) },singleLine=true,keyboardOptions=KeyboardOptions(keyboardType=KeyboardType.Decimal),enabled=s.writable && s.transaction.isBlank(),modifier=Modifier.fillMaxWidth()) } }
        Action("应用为试用配置","network.apply",s.writable && s.transaction.isBlank() && (!static || Wire.ipv4(ip) && Wire.ipv4(gateway) && Wire.ipv4(dns) && prefix.toIntOrNull() in 1..30)) { confirm { c.prepareNetwork(if(static) mapOf("mode" to "static","ip" to ip,"prefix_length" to prefix.toInt(),"gateway" to gateway,"dns" to dns) else mapOf("mode" to "dhcp")) } }
    }
    val broadcastRecovery=!s.connected && !s.demo && s.busy.isBlank() && s.transactionKind=="network" && s.networks.isNotEmpty()
    Section("配置结果与恢复") { Caption("设备：${s.transactionDevice.ifEmpty { s.deviceId.ifEmpty { "尚未连接" } }}\n当前地址：${s.address.ifEmpty { "尚未读取" }}\n事务：${s.transaction.ifEmpty { "无待处理事务" }}")
        if(s.transaction.isNotBlank()) { Line("原地址",s.transactionOriginalAddress.ifBlank { "未记录" });Line("候选地址",s.transactionCandidateAddress.ifBlank { "未记录" });Caption("板端初始确认窗口：${s.transactionTimeoutSeconds} 秒；当前剩余时间需查询板端，离开页面不会暂停。") }
        Action("查询事务结果","network.transaction.query",(s.connected || broadcastRecovery) && s.transaction.isNotBlank(),secondary=true) { requestLan { c.queryTransaction() } }
        Action("回滚配置","network.transaction.rollback",(s.writable || broadcastRecovery) && s.transaction.isNotBlank(),danger=true) { requestLan { c.resolveTransaction(false) } }
        Action("验证后确认保存","network.transaction.confirm",(s.writable && s.transactionDevice==s.deviceId || broadcastRecovery) && s.transaction.isNotBlank() && s.transactionPhase=="APPLIED") { confirm { requestLan { c.resolveTransaction(true) } } }
        Caption("地址变化后可在原局域网广播查询、回滚，或重新连接同 ID 设备核实。广播恢复仍需真板验收。") }
}

@Composable private fun FirmwarePage(choose: ()->Unit) {
    Notice("使用 USB OTG 连接 BOOTSEL 设备。当前板端协议不提供网络固件升级。")
    Section("固件文件") { Action("选择 .uf2 固件","firmware.choose",onClick=choose);Caption("校验 RP2350 Arm-S、块号、连续地址和 SHA256；保护末尾 8 KiB 配置区。") }
    Section("连接开发板") { Text("1   停止音频并断开原 USB Host");Caption("维护时开发板将暂时离线。");Text("2   进入 BOOTSEL 并连接手机 OTG");Caption("需要设备级 USB 授权。");Text("3   核对目标设备与文件");Caption("只能写入经过识别的受支持开发板。") }
    Section("写入后的验证") { Caption("设备重启后重新发现，核对固件版本与设备身份。USB 断开不代表升级成功。") }
    Action("OTG 写入尚未验收","firmware.write",false) {};Caption("此开发预览支持选择与校验固件，暂未实现 MSC/SAF BOOTSEL 写入。")
}
@Composable private fun RecoveryPage(s: BridgeState,go: (String)->Unit) { val context=LocalContext.current
    Section(if(s.connected) "当前${s.role}" else "尚未连接声卡") { Caption(if(s.connected && !s.owner) "另一客户端正在管理，暂时不能修改或启动音频。" else "选择 Wi-Fi 或有线网络，开始查找开发板。");Action("查找声卡","recovery.device") { go("device") } }
    Section("权限与隐私") { Caption("允许麦克风权限后仍需主动启用输入。拒绝麦克风不影响监听。")
        Action("查看权限设置",secondary=true) { context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,android.net.Uri.parse("package:${context.packageName}"))) } }
    Section("网络配置结果") { Caption(if(s.transaction.isBlank()) "没有待处理的配置事务。" else "结果待核实，请查询或回滚原事务。");Action("查询与恢复",secondary=true) { go("network") } }
    if(s.info.isNotEmpty()) Section("板端状态快照") { Text(Json.encode(s.info),fontSize=12.sp) }
}
@Composable private fun LogsPage(s: BridgeState) { var query by rememberSaveable { mutableStateOf("") };OutlinedTextField(query,{ query=it },label={ Text("筛选日志") },modifier=Modifier.fillMaxWidth());Section("运行日志","仅记录状态与错误，不保存录音。最多展示最近 300 条。") { if(s.log.isEmpty()) Caption("暂无日志") else s.log.filter { it.contains(query,true) }.forEach { Text(it,fontSize=13.sp) } } }
@Composable private fun PortsPage(s: BridgeState,c: BridgeController) { var values by rememberSaveable { mutableStateOf(s.ports.map { if(it==0) "" else it.toString() }) };Notice("留空表示自动；修改后重新启用音频生效。")
    listOf("播放" to listOf(0,1),"输入" to listOf(2,3)).forEach { (name,indices)->Section(name) { indices.forEach { index->OutlinedTextField(values[index],{ text->values=values.toMutableList().also { it[index]=text } },label={ Text(if(index%2==0) "板端 UDP 端口" else "手机 UDP 端口") },placeholder={ Text("自动") },keyboardOptions=KeyboardOptions(keyboardType=KeyboardType.Number),singleLine=true,modifier=Modifier.fillMaxWidth()) } } }
    Action("保存端口策略","ports.save") { runCatching { c.ports(values.map { if(it.isBlank()) 0 else it.toInt() }) }.onFailure { c.message("端口须为 1024–65535，同一端两路端口不能相同，板端避开 49160 / 49161。") } };Caption(s.actualPorts)
}
@Composable private fun AboutPage() { Section("USB 音频桥接") { Image(painterResource(R.drawable.app_icon),"应用图标",Modifier.size(64.dp));Text("Android 0.1.0-dev",fontWeight=FontWeight.Bold);Caption("Kotlin · Jetpack Compose\n控制协议 UABC v1 · 发现 UABD v1\n播放 PCM UABA v1 · 输入 UABM v1");Notice("开发预览：基础界面、连接和 PCM 数据路径。压缩、FEC、DSP、时钟辅助与 OTG 写入仍待后续实现；广播恢复已接入，等待真板验收。") };Section("更新日志") { Caption("2026-10-23\n建立四个主入口和手机子页；接入设备发现、管理连接、PCM 监听与独立麦克风；增加配置事务恢复记录及固件文件校验。") };Section("许可证") { Caption("AndroidX / Jetpack Compose：Apache License 2.0\nKotlin / kotlinx.coroutines：Apache License 2.0\n系统音频接口：Android SDK\n项目许可证详见仓库 LICENSE。") } }

@Composable private fun ManualDialog(dismiss: ()->Unit,connect: (String,Int)->Unit) { var ip by rememberSaveable { mutableStateOf("") };var port by rememberSaveable { mutableStateOf("49161") };val valid=Wire.ipv4(ip) && ip!="0.0.0.0" && port.toIntOrNull() in 1..65535
    AlertDialog(onDismissRequest=dismiss,title={ Text("手动连接声卡") },text={ Column(verticalArrangement=Arrangement.spacedBy(12.dp)) { OutlinedTextField(ip,{ ip=it },label={ Text("IPv4 地址") },singleLine=true,keyboardOptions=KeyboardOptions(keyboardType=KeyboardType.Decimal),modifier=Modifier.testTag("manual.ip"));OutlinedTextField(port,{ port=it },label={ Text("TCP 端口") },singleLine=true,keyboardOptions=KeyboardOptions(keyboardType=KeyboardType.Number),modifier=Modifier.testTag("manual.port"));Caption("通过当前选定的局域网连接，握手后核实设备身份。") } },confirmButton={ TextButton(onClick={ connect(ip,port.toInt()) },enabled=valid,modifier=Modifier.testTag("manual.connect")) { Text("连接") } },dismissButton={ TextButton(onClick=dismiss) { Text("取消") } })
}
