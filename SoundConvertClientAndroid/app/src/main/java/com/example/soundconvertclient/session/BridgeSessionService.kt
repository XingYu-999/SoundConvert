package com.example.soundconvertclient.session

import android.app.*
import android.content.*
import android.content.pm.ServiceInfo
import android.media.AudioManager
import android.os.*
import androidx.core.app.NotificationCompat
import com.example.soundconvertclient.MainActivity
import com.example.soundconvertclient.R

class BridgeSessionService: Service() {
    inner class LocalBinder: Binder() { val controller get()=this@BridgeSessionService.controller }
    lateinit var controller: BridgeController; private set
    private var promoted=false
    private val noisy=object: BroadcastReceiver() { override fun onReceive(context: Context?,intent: Intent?) { controller.unplugged() } }
    override fun onCreate() {
        super.onCreate();if(Build.VERSION.SDK_INT>=26) getSystemService(NotificationManager::class.java).createNotificationChannel(NotificationChannel("bridge","音频桥接运行状态",NotificationManager.IMPORTANCE_LOW))
        controller=BridgeController(this,::promote,::demote)
        if(Build.VERSION.SDK_INT>=33) registerReceiver(noisy,IntentFilter(AudioManager.ACTION_AUDIO_BECOMING_NOISY),RECEIVER_NOT_EXPORTED) else @Suppress("DEPRECATION") registerReceiver(noisy,IntentFilter(AudioManager.ACTION_AUDIO_BECOMING_NOISY))
    }
    override fun onBind(intent: Intent?)=LocalBinder()
    override fun onStartCommand(intent: Intent?,flags: Int,startId: Int): Int { when(intent?.action) { "stop_input"->controller.stopCapture();"stop_audio"->controller.stopAll();"disconnect"->controller.disconnect() };return START_NOT_STICKY }
    private fun promote(play: Boolean,mic: Boolean) {
        startService(Intent(this,BridgeSessionService::class.java))
        val open=PendingIntent.getActivity(this,0,Intent(this,MainActivity::class.java),PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        fun action(name: String)=PendingIntent.getService(this,name.hashCode(),Intent(this,BridgeSessionService::class.java).setAction(name),PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n=NotificationCompat.Builder(this,"bridge").setSmallIcon(R.drawable.ic_notification).setContentTitle("USB 音频桥接")
            .setContentText(if(mic) "麦克风采集中 · ${if(play) "监听已启用" else "监听关闭"}" else if(play) "监听已启用 · 输入关闭" else "声卡管理连接 · 输入关闭")
            .setContentIntent(open).setOngoing(true).setSilent(true).addAction(0,"停止音频",action("stop_audio")).addAction(0,"断开连接",action("disconnect")).apply { if(mic) addAction(0,"停止输入",action("stop_input")) }.build()
        if(Build.VERSION.SDK_INT>=29) { var types=ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE;if(play) types=types or ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK;if(mic && Build.VERSION.SDK_INT>=30) types=types or ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE;startForeground(41,n,types) } else startForeground(41,n)
        promoted=true
    }
    private fun demote() { if(promoted) { stopForeground(STOP_FOREGROUND_REMOVE);promoted=false };stopSelf() }
    override fun onDestroy() { controller.close();unregisterReceiver(noisy);demote();super.onDestroy() }
}
