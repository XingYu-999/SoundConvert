using UsbAudioBridge;

namespace UsbAudioBridge.Checks;

static class AdaptiveFirmwareChecks
{
    public static async Task<int> RunAsync()
    {
        var policy=new AdaptivePlayback();
        var cadence=PlaybackCadence.For(AudioTransportCodec.Sbc,false,true);
        int buffer=cadence.StartupBuffer,interval=cadence.NormalInterval,changes=0;
        for(int sec=0;sec<=15;sec++){
            var change=policy.Observe(sec,new(120,10,sec/5,0,0,sec),buffer,interval,cadence,true,true);
            if(change is {} next){buffer=next.BufferMs;interval=next.IntervalMs;changes++;}
            if(sec==1 && buffer!=cadence.StartupBuffer)throw new Exception("Isolated spikes must not enlarge the cap");
        }
        if(buffer!=cadence.MaximumBuffer || interval!=cadence.StressInterval || changes>3)throw new Exception("Adaptive reaction/hysteresis");
        int peak=buffer,slow=interval;
        for(int sec=16;sec<161;sec++){
            var change=policy.Observe(sec,new(6,10,3,0,0,15),buffer,interval,cadence,true,true);
            if(change is {} next){buffer=next.BufferMs;interval=next.IntervalMs;}
        }
        if(buffer>=peak || interval>=slow || interval<2)throw new Exception("Adaptive recovery");
        var wireless=PlaybackCadence.For(AudioTransportCodec.Pcm,false,true);
        policy.Reset();
        buffer=wireless.StartupBuffer;interval=wireless.StartupInterval;
        // A coalesced delivery can precede a long gap without ever bringing
        // the render cursor close to the newest sample.
        for(int sec=0;sec<=20;sec++){
            var change=policy.Observe(sec,new(72,10,0,0,0,0){DepletionMs=10},buffer,interval,wireless,true,true);
            if(change is {} next){buffer=next.BufferMs;interval=next.IntervalMs;}
        }
        if(buffer!=wireless.MinimumBuffer)throw new Exception("A covered Wi-Fi gap grew the render reserve");
        var starved=policy.Observe(21,new(72,10,1,0,0,0){DepletionMs=21},buffer,interval,wireless,true,true);
        if(starved is not {} raised||raised.BufferMs<=buffer)throw new Exception("Wireless underrun did not restore margin");
        for(int sec=22;sec<=25;sec++){
            var repeat=policy.Observe(sec,new(4,10,1,0,0,0){DepletionMs=2},raised.BufferMs,interval,wireless,true,true);
            if(repeat is {} extra&&extra.BufferMs>raised.BufferMs)throw new Exception("Repeatedly enlarged buffer for the same stall");
        }
        policy.Reset();
        for(int sec=0;sec<30;sec++)
            if(policy.Observe(sec,new(900,10,sec,sec,sec,sec),80,4,cadence,false,false)!=null)
                throw new Exception("Manual parameters changed");
        policy.Reset();
        var pcm=PlaybackCadence.For(AudioTransportCodec.Pcm,false,false);
        buffer=pcm.StartupBuffer;interval=pcm.StartupInterval;
        for(int sec=0;sec<=120;sec++){
            // Outage and occasional large gaps without deficits, then
            // repeated stalls, then persistent loss without delivery jitter.
            double gap=sec==10?1500:sec%15==0||sec is >30 and <=42?50:3;
            long losses=Math.Clamp(sec-42,0,60);
            var change=policy.Observe(sec,new(gap,10,sec>=10?1:0,losses*48,losses,losses*2),
                buffer,interval,pcm,true,true);
            if(change is {} next){buffer=next.BufferMs;interval=next.IntervalMs;}
            if(buffer>80||buffer<36)throw new Exception("Wired latency budget");
            if(sec==25 && (buffer!=36||interval!=1))throw new Exception("One outage must not increase latency");
            if(sec==42 && (buffer!=80||interval!=2))throw new Exception("Wired PCM timing must respond to recurring delays");
            if(sec==102 && buffer!=36)throw new Exception("Ongoing loss or repairs must not block shrink");
        }
        if(interval!=1)throw new Exception("Wired PCM timing did not recover");
        policy.Reset();
        if(pcm.StartupBuffer!=44||pcm.StartupInterval!=1)throw new Exception("Wired startup latency");
        for(int i=0;i<12;i++)
            if(policy.Observe(i,new(18,10,0,0,0,0){DepletionMs=3},36,1,pcm,true,true)!=null)
                throw new Exception("Covered Ethernet batches should keep the low waterline");
        if(policy.Observe(12,new(3,10,1,0,0,0),36,1,pcm,true,true) is not {BufferMs:>=44})
            throw new Exception("Render starvation should immediately add a step even on a quiet network");
        policy.Reset();
        policy.Observe(0,new(2,10,0,0,0,0),36,1,pcm,true,false);
        buffer=36;
        for(int sec=1;sec<=95;sec++){
            bool burst=sec is 1 or 22;
            var s=new PlaybackSample(burst?17:2,10,0,0,0,sec<22?1:2){DepletionMs=burst?11:1};
            buffer=policy.Observe(sec,s,buffer,1,pcm,true,false)?.BufferMs??buffer;
            if(sec==1 && buffer!=44 || sec==15 && buffer!=36)
                throw new Exception("An isolated covered stall must not pin the high waterline");
            if(sec is >=22 and <=86 && buffer<52)throw new Exception("Wired burst protection expired early");
        }
        if(buffer!=36)throw new Exception("Wired burst protection should expire on a stable stream");
        var ring=new AudioBuffer(40);ring.SetMaximumBufferMs(500);ring.SetMaximumBufferMs(4);
        if(ring.MaximumBufferMs!=4)throw new Exception("Live buffer limit");
        var codecs=new AdaptiveCodecPolicy();
        codecs.Observe(0,new(0,0,0,0),48000,4,false,wireless:true);
        for(int i=1;i<=2;i++)
            if(codecs.Observe(i,new(i*192,0,i,0),48000,26,false,wireless:true)!=CodecAdjustment.Keep)
                throw new Exception("Two isolated 4 ms losses must not force an SBC handover");
        if(codecs.Observe(3,new(800,0,4,0),48000,35,false,wireless:true)!=CodecAdjustment.Protect)
            throw new Exception("Sustained wireless damage must still trigger bitrate protection");
        codecs.ResetWindow();
        if(AdaptiveCodecPolicy.ProtectionBitpool(AudioTransportCodec.Sbc,32)>=32 ||
            AdaptiveCodecPolicy.ProtectionBitpool(AudioTransportCodec.Sbc,2)!=2 ||
            AdaptiveCodecPolicy.ProtectionBitpool(AudioTransportCodec.Pcm,2)!=32)
            throw new Exception("Fallback quality must respect the active codec");
        for(int t=0;t<10;t++)
            if(codecs.Observe(t,new(0,0,t,0),48000,40,false)!=CodecAdjustment.Keep)
                throw new Exception("Timely wireless repairs must not change the user's codec");
        if(codecs.Observe(10,new(2400,1,14,2),48000,150,false)!=CodecAdjustment.Protect)
            throw new Exception("Confirmed audible network loss did not trigger optional protection");
        for(int t=11;t<311;t++)
            if(codecs.Observe(t,new(2400,1,0,0),48000,12,true)!=CodecAdjustment.Keep)
                throw new Exception("Premature codec restoration");
        if(codecs.Observe(311,new(2400,1,0,0),48000,12,true)!=CodecAdjustment.Restore)
            throw new Exception("Preferred codec did not return after stable playback");
        codecs.Observe(312,new(2400,1,0,0),48000,12,false);
        if(codecs.Observe(313,new(4800,2,0,0),48000,12,false)!=CodecAdjustment.Keep)
            throw new Exception("Local output issue incorrectly attributed to transport");
        foreach(var board in new[]{FirmwareBoard.Wired,FirmwareBoard.Wireless}){
            if(BundledFirmware.Classify(board.Model,BundledFirmware.ReleaseFor(board.Model))!=FirmwareCompatibility.Current ||
               BundledFirmware.Classify(board.Model,"V0.13.6")!=FirmwareCompatibility.Older ||
               BundledFirmware.Classify(board.Model,"V20.0.0")!=FirmwareCompatibility.Newer ||
               BundledFirmware.Classify(board.Model,"unknown")!=FirmwareCompatibility.Unknown)throw new Exception("Firmware bounds");
            if((await BundledFirmware.UsbAsync(board)).Board!=board)throw new Exception("Embedded UF2");
            var package=await LanFirmwarePackage.LoadAsync(BundledFirmware.PackageFor(board.Model));
            if(!(await BundledFirmware.UsbAsync(board,true)).IsPartitionTable || package.Board!=board ||
                package.Version!=BundledFirmware.ReleaseFor(board.Model))throw new Exception("Embedded partition/OTA resource");
        }
        if(BundledFirmware.Classify(FirmwareBoard.Wired.Model,"V0.14.0")!=FirmwareCompatibility.Older ||
            BundledFirmware.Classify(FirmwareBoard.Wireless.Model,"V0.14.1")!=FirmwareCompatibility.Newer)
            throw new Exception("Each board must use its own firmware version");
        Console.WriteLine("PASS: adaptive escalation/recovery/manual limits, firmware bounds, both embedded UF2 images, partition table and signed OTA package");
        return 26;
    }
}
