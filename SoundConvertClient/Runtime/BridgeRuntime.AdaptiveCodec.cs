using System.Diagnostics;
using UsbAudioBridge;

namespace SoundConvertClient;

public sealed partial class BridgeRuntime
{
    readonly AdaptiveCodecPolicy codecPolicy=new();
    bool allowCodecFallback=true,codecProtected;
    AudioTransportCodec selectedStreamCodec;
    int selectedStreamPool;
    DateTimeOffset retryCodecAfter;
    string codecFallbackStatus="";
    public bool AllowCodecFallback {
        get=>allowCodecFallback;
        set{
            if(allowCodecFallback==value)return;
            Set(ref allowCodecFallback,value);codecPolicy.ResetWindow();retryCodecAfter=default;TuningEdited();
        }
    }
    public bool CodecFallbackSupported=>(SbcSupported||CompressionSupported)&&!BluetoothPath;
    public bool HasCodecFallbackStatus=>codecFallbackStatus.Length!=0;
    public string CodecFallbackStatus {
        get=>codecFallbackStatus;
        private set{Set(ref codecFallbackStatus,value);Changed(nameof(HasCodecFallbackStatus));}
    }

    AudioReceiver OpenReceiver(UdpPortSettings ports,AudioTransportCodec codec,int pool,bool fec,bool clock,int interval,int limit) =>
        new(Session,LocalAddress,ports.SoftwarePlayback,requestFec:fec,codec:codec,observeClock:clock,
            boardPort:ports.BoardPlayback,sbcBitpool:pool,playbackBufferMs:limit,sendIntervalMs:interval,indexedPlayback:true);

    async Task EvaluateCodecAsync(AudioReceiver rx,WindowsAudio output,StreamDescriptor stream,double gap,bool active)
    {
        if(!CodecFallbackSupported||rx.IsRecovering||DateTimeOffset.UtcNow<retryCodecAfter)return;
        AudioTransportCodec target=selectedStreamCodec;int pool=selectedStreamPool;
        bool protect=false;
        if(AllowCodecFallback){
            if(!active){codecPolicy.ResetWindow();return;}
            var health=new CodecHealth(Interlocked.Read(ref output.Buffer.PermanentGapSourceFrames),
                Interlocked.Read(ref output.Buffer.SteadyUnderruns),Interlocked.Read(ref rx.SequenceGapPackets),rx.RepairExpirations);
            var action=codecPolicy.Observe(Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency,health,
                stream.Format.SampleRate,gap,codecProtected,WirelessSupported);
            if(action==CodecAdjustment.Keep)return;
            protect=action==CodecAdjustment.Protect;
            if(protect){
                if(SbcSupported&&SbcDecoder.Supports(stream.Format.SampleRate)){
                    target=AudioTransportCodec.Sbc;pool=AdaptiveCodecPolicy.ProtectionBitpool(selectedStreamCodec,selectedStreamPool);
                }else if(CompressionSupported && selectedStreamCodec==AudioTransportCodec.Pcm)
                    target=AudioTransportCodec.ImaAdpcm;
                else return;
            }
        }else if(!codecProtected)return;
        if(target==stream.Codec&&(target!=AudioTransportCodec.Sbc||pool==stream.SbcBitpool))return;
        var ports=activePlaybackUdpPorts;
        if(ports==null)return;
        bool previousProtection=codecProtected;
        bool observeClock=clockObservation!=null;
        if(observeClock)await StopClockObservation();
        receiver=null; // The old receiver must release its UDP socket before rebinding.
        async Task<AudioReceiver> StartReplacement(AudioTransportCodec codec,int bitpool)
        {
            int interval=AutoSendIntervalEnabled?PlaybackCadence.For(codec,stream.FecEnabled,WirelessSupported).NormalInterval:SendIntervalMs;
            var replacement=OpenReceiver(ports,codec,bitpool,stream.FecEnabled,observeClock,TimedSendActive?interval:0,output.Buffer.MaximumBufferMs);
            bool first=true;
            replacement.Packet+=p=>{
                if(first){
                    first=false;
                    if(stream.FollowUsb && replacement.Descriptor is { FollowUsb:true } next && next.Epoch==stream.Epoch)
                        output.Buffer.ContinueWithCodec(p,unchecked(stream.Token+stream.Epoch));
                }
                output.Buffer.Add(p);
            };
            try{
                await replacement.StartAsync(lifetime.Token);
                if(observeClock)clockObservation=new(replacement,output,clockMode,clockStage);
                if(AutoSendIntervalEnabled)autoIntervalMs=interval;
                return replacement;
            }catch{await replacement.DisposeAsync();throw;}
        }
        try{
            await rx.DisposeAsync();
            receiver=await StartReplacement(target,pool);codecProtected=protect;
            CodecFallbackStatus=protect?$"持续缺帧，已临时使用 {target.WireName()}"+(target==AudioTransportCodec.Sbc?$" · bitpool {pool}":"")
                :$"已恢复所选编码 {selectedStreamCodec.WireName()}";
            TuningStatus=CodecFallbackStatus;Log(CodecFallbackStatus);
        }catch(Exception e) when(!shuttingDown){
            retryCodecAfter=DateTimeOffset.UtcNow.AddSeconds(30);
            CodecFallbackStatus="编码切换未完成："+e.Message;Log(CodecFallbackStatus);
            if(control?.IsConnected==true){
                try{receiver=await StartReplacement(stream.Codec,stream.SbcBitpool);codecProtected=previousProtection;}
                catch(Exception recovery){Log("等待恢复监听："+recovery.Message);}
            }
        }finally{codecPolicy.ResetWindow();tuningReceiver=null;NotifyTuning();RefreshShell();}
    }
}
