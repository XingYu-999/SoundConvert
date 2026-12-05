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
            if(buffer>80||buffer<40)throw new Exception("Wired latency budget");
            if(sec==25 && (buffer!=40||interval!=1))throw new Exception("One outage must not increase latency");
            if(sec==42 && (buffer!=80||interval!=2))throw new Exception("Wired PCM timing must respond to recurring delays");
            if(sec==102 && buffer!=40)throw new Exception("Ongoing loss or repairs must not block shrink");
        }
        if(interval!=1)throw new Exception("Wired PCM timing did not recover");
        var ring=new AudioBuffer(40);ring.SetMaximumBufferMs(500);ring.SetMaximumBufferMs(4);
        if(ring.MaximumBufferMs!=4)throw new Exception("Live buffer limit");
        var codecs=new AdaptiveCodecPolicy();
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
        }
        if(BundledFirmware.Classify(FirmwareBoard.Wired.Model,"V0.14.0")!=FirmwareCompatibility.Older ||
            BundledFirmware.Classify(FirmwareBoard.Wireless.Model,"V0.14.1")!=FirmwareCompatibility.Newer)
            throw new Exception("Each board must use its own firmware version");
        if(!(await BundledFirmware.UsbAsync(FirmwareBoard.Wireless,true)).IsWirelessPartitionTable ||
            (await LanFirmwarePackage.LoadAsync(BundledFirmware.WirelessPackage)).Version!=BundledFirmware.Release)
            throw new Exception("Embedded partition/OTA resource");
        Console.WriteLine("PASS: adaptive escalation/recovery/manual limits, firmware bounds, both embedded UF2 images, partition table and signed OTA package");
        return 15;
    }
}
