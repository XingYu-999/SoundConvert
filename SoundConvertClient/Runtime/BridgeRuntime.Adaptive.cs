using System.Diagnostics;
using UsbAudioBridge;

namespace SoundConvertClient;

public sealed partial class BridgeRuntime
{
    readonly AdaptivePlayback adaptivePlayback=new();
    bool autoBufferEnabled=true,autoSendIntervalEnabled=true;
    int sendIntervalMs=4,autoBufferMs=44,autoIntervalMs=1;
    string tuningStatus="等待音频采样";
    Task tuningPoll=Task.CompletedTask;
    AudioReceiver? tuningReceiver;
    ulong tuningToken;
    uint tuningEpoch;
    long lastTuningPackets;
    DateTimeOffset retryIntervalAfter;
    long tuningSaveAt;
    void InitializePlaybackTuning()
    {
        // Automatic values describe this stream only. In particular, never
        // restore a high-water mark saved by an older client.
        var profile=BluetoothAudioEnabled?PlaybackCadence.Bluetooth:PlaybackCadence.For(TransportCodec,NetworkFecEnabled,WirelessSupported);
        autoBufferMs=profile.StartupBuffer;autoIntervalMs=profile.StartupInterval;
        NotifyTuning();
    }

    public bool AutoBufferEnabled {
        get=>autoBufferEnabled;
        set { if(value==autoBufferEnabled)return;Set(ref autoBufferEnabled,value);TuningEdited(); }
    }
    public bool AutoSendIntervalEnabled {
        get=>autoSendIntervalEnabled;
        set { if(value==autoSendIntervalEnabled)return;Set(ref autoSendIntervalEnabled,value);TuningEdited(); }
    }
    public int SendIntervalMs {
        get=>sendIntervalMs;
        set {value=Math.Clamp(value,1,12);if(value==sendIntervalMs)return;Set(ref sendIntervalMs,value);TuningEdited();}
    }
    public int BufferSliderMs {get=>AutoBufferEnabled?(audio?.Buffer.MaximumBufferMs??autoBufferMs):MaximumBufferMs;set{if(!AutoBufferEnabled)MaximumBufferMs=value;}}
    int RequestedIntervalMs=>AutoSendIntervalEnabled?autoIntervalMs:SendIntervalMs;
    public int IntervalSliderMs {get=>AutoSendIntervalEnabled&&receiver is {SendIntervalMs:>0} rx?rx.SendIntervalMs:RequestedIntervalMs;set{if(!AutoSendIntervalEnabled)SendIntervalMs=value;}}
    public string TuningStatus {get=>tuningStatus;private set=>Set(ref tuningStatus,value);}
    void NotifyTuning(){
        Changed(nameof(BufferSliderMs));Changed(nameof(IntervalSliderMs));Changed(nameof(BufferBudgetSummary));
    }
    void TuningEdited(){
        adaptivePlayback.Reset();NotifyTuning();
        if(!initializing)tuningSaveAt=Stopwatch.GetTimestamp()+Stopwatch.Frequency/3;
    }
    void SavePendingTuning(bool force=false){
        if(tuningSaveAt==0 || (!force&&Stopwatch.GetTimestamp()<tuningSaveAt))return;
        LocalStore.SaveSettings(CurrentSettings());tuningSaveAt=0;
    }
    async Task PollLiveTuning()
    {
        if(shuttingDown||IsBusy||audio is null||receiver is null)return;
        await commands.WaitAsync(lifetime.Token);
        try{
            if(shuttingDown||IsBusy||audio is null||receiver is null)return;
            var rx=receiver;var buffer=audio.Buffer;var desc=rx.Descriptor;
            if(desc is null)return;
            if(tuningReceiver!=rx || tuningToken!=desc.Token || tuningEpoch!=desc.Epoch){
                tuningReceiver=rx;tuningToken=desc.Token;tuningEpoch=desc.Epoch;
                adaptivePlayback.Reset();codecPolicy.ResetWindow();lastTuningPackets=0;retryIntervalAfter=default;
                TuningStatus="等待稳定性采样";
            }
            long packets=Interlocked.Read(ref rx.Accepted);
            // Only advancing decoded audio feeds the latency policy. Probe,
            // parity, stale datagrams and idle USB periods are not samples.
            double gap=buffer.TakeFrontierGapMs();
            double? depletion=buffer.TakePeakDepletionMs();
            var cadence=rx.IsBluetooth?PlaybackCadence.Bluetooth:PlaybackCadence.For(desc.Codec,desc.FecEnabled,WirelessSupported);
            bool active=!rx.IsRecovering && packets!=lastTuningPackets && rx.LastAudioAgeMs is <1000;
            if(active){
                if(TuningStatus=="等待稳定性采样")TuningStatus=AutoBufferEnabled||!rx.IsBluetooth&&TimedSendActive&&AutoSendIntervalEnabled?"正在监测到包间隔、补发和播放欠载":"使用手动设置";
                var sample=new PlaybackSample(gap,Math.Max(1,buffer.CurrentReadFrames*1000d/buffer.OutputSampleRate),
                    Interlocked.Read(ref buffer.SteadyUnderruns),Interlocked.Read(ref buffer.MissingFrames),Interlocked.Read(ref buffer.Overflows),rx.RepairRequests)
                    {DepletionMs=depletion};
                var change=adaptivePlayback.Observe(Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency,sample,
                    AutoBufferEnabled?autoBufferMs:MaximumBufferMs,RequestedIntervalMs,cadence,
                    AutoBufferEnabled,!rx.IsBluetooth&&TimedSendActive&&AutoSendIntervalEnabled);
                if(change is {} adjustment){
                    if(AutoBufferEnabled)autoBufferMs=adjustment.BufferMs;
                    if(!rx.IsBluetooth&&TimedSendActive&&AutoSendIntervalEnabled)autoIntervalMs=adjustment.IntervalMs;
                    TuningStatus=$"{DateTime.Now:HH:mm:ss} {adjustment.Reason} · 目标上限 {adjustment.BufferMs} ms";
                    NotifyTuning();
                }
            }else{adaptivePlayback.Reset();}
            lastTuningPackets=packets;
            if(AutoBufferEnabled){
                // Switching from a large manual backlog should return to live
                // audio immediately. Normal automatic changes slew smoothly.
                if(buffer.MaximumBufferMs>cadence.MaximumBuffer)buffer.SetMaximumBufferMs(autoBufferMs);
                buffer.SetAutomaticMaximumBufferMs(autoBufferMs,WirelessSupported,cadence.BurstReserveMs);
            }
            else buffer.SetMaximumBufferMs(MaximumBufferMs);
            rx.SetPlaybackBufferMs(buffer.MaximumBufferMs);
            if(AutoBufferEnabled)Changed(nameof(BufferSliderMs));
            int desired=!rx.IsBluetooth&&TimedSendActive?RequestedIntervalMs:0;
            if(rx.SendIntervalMs!=desired && !rx.IsRecovering && DateTimeOffset.UtcNow>=retryIntervalAfter){
                retryIntervalAfter=DateTimeOffset.UtcNow.AddSeconds(5);
                await rx.SetSendIntervalAsync(desired,lifetime.Token);retryIntervalAfter=default;
                TuningStatus=$"{DateTime.Now:HH:mm:ss} 开发板已确认"+(desired==0?"关闭定时发送":$"发送间隔 {desired} ms");
                NotifyTuning();
            }
            if(!rx.IsBluetooth)await EvaluateCodecAsync(rx,audio,desc,gap,active);
        }catch(Exception ex) when(!shuttingDown){TuningStatus="发送间隔尚未确认："+ex.Message;}
        finally{commands.Release();}
    }
}
