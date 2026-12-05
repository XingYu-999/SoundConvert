package com.example.soundconvertclient

import android.Manifest
import android.content.*
import android.content.pm.PackageManager
import android.net.Uri
import android.os.*
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.*
import androidx.lifecycle.lifecycleScope
import com.example.soundconvertclient.protocol.Uf2
import com.example.soundconvertclient.session.*
import com.example.soundconvertclient.ui.BridgeApp
import com.example.soundconvertclient.ui.theme.SoundConvertClientTheme
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class MainActivity: ComponentActivity() {
    private var controller by mutableStateOf<BridgeController?>(null)
    private var pending: (()->Unit)?=null
    private var bound=false
    private val permission=registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { result ->
        val action=pending;pending=null;if(result.values.all { it }) action?.invoke() else controller?.message("权限未开启，可在系统应用设置中恢复。监听和麦克风权限相互独立。")
    }
    private val firmware=registerForActivityResult(ActivityResultContracts.OpenDocument()) { uri -> uri?.let { loadFirmware(it) } }
    private val export=registerForActivityResult(ActivityResultContracts.CreateDocument("application/json")) { uri -> uri?.let { lifecycleScope.launch(Dispatchers.IO) { runCatching { contentResolver.openOutputStream(it)?.use { stream->stream.write((controller?.report() ?: "{}").toByteArray()) } }.onSuccess { controller?.message("诊断报告已导出，不含录音") }.onFailure { e->controller?.message("导出失败：${e.message}") } } } }
    private val connection=object: ServiceConnection {
        override fun onServiceConnected(name: ComponentName?,binder: IBinder?) { controller=(binder as BridgeSessionService.LocalBinder).controller;controller?.connectRecent() }
        override fun onServiceDisconnected(name: ComponentName?) { controller=null }
    }
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState);enableEdgeToEdge()
        bound=bindService(Intent(this,BridgeSessionService::class.java),connection,BIND_AUTO_CREATE)
        setContent { SoundConvertClientTheme { val c=controller;if(c!=null) BridgeApp(c,::requestMic,::requestLan,::requestNotifications,{ firmware.launch(arrayOf("*/*")) },{ export.launch("SoundConvert-diagnostics.json") },::exit) } }
    }
    private fun request(permissionName: String,action: ()->Unit) { if(checkSelfPermission(permissionName)==PackageManager.PERMISSION_GRANTED) action() else { pending=action;permission.launch(arrayOf(permissionName)) } }
    private fun requestMic() { request(Manifest.permission.RECORD_AUDIO) { controller?.startCapture() } }
    private fun requestLan(action: ()->Unit) { if(Build.VERSION.SDK_INT>=37) request("android.permission.ACCESS_LOCAL_NETWORK",action) else action() }
    private fun requestNotifications() { if(Build.VERSION.SDK_INT>=33) request(Manifest.permission.POST_NOTIFICATIONS) { controller?.message("运行通知已允许") } }
    private fun loadFirmware(uri: Uri) { lifecycleScope.launch { val result=withContext(Dispatchers.IO) { runCatching { contentResolver.openInputStream(uri)!!.use { input -> val bytes=input.readBytesLimited(Uf2.MAX_BYTES);Uf2.parse(bytes) } } };result.onSuccess { image->controller?.message("固件校验通过 · RP2350 Arm-S\n${image.payloadBytes} 字节有效载荷\nSHA256\n${image.sha256}\n\nOTG 写入尚未验收，当前版本不开放写入。") }.onFailure { e->controller?.message("固件校验失败：${e.message}") } } }
    private fun java.io.InputStream.readBytesLimited(max: Int): ByteArray { val out=java.io.ByteArrayOutputStream();val buffer=ByteArray(16384);while(true) { val count=read(buffer);if(count<0) break;require(out.size()+count<=max) { "固件超过 8 MiB" };out.write(buffer,0,count) };return out.toByteArray() }
    private fun exit() { controller?.disconnect();finishAndRemoveTask() }
    override fun onStop() { super.onStop();if(!isChangingConfigurations) controller?.onHidden() }
    override fun onDestroy() { if(bound) unbindService(connection);super.onDestroy() }
}
