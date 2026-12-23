namespace UsbAudioBridge;

public readonly record struct PlaybackSample(double GapMs,double ReadMs,long Underruns,long Missing,long Overflows,long Repairs)
{
    public double? DepletionMs { get; init; }
}
public readonly record struct PlaybackAdjustment(int BufferMs,int IntervalMs,string Reason);

public readonly record struct PlaybackCadence(int MinimumBuffer,int StartupBuffer,int MaximumBuffer,
    int NormalInterval,int StressInterval,int StartupInterval)
{
    public bool Wireless { get; init; }
    // RFCOMM may release many milliseconds of ordered data at once.
    // Reserve refill space independently from the pre-roll target.
    public int BurstReserveMs { get; init; }
    public static PlaybackCadence Bluetooth => new(96,144,192,0,0,0){Wireless=true,BurstReserveMs=32};
    public static PlaybackCadence For(AudioTransportCodec codec,bool fec,bool wireless)
    {
        bool sbc=codec==AudioTransportCodec.Sbc;
        // With 10 ms render callbacks these caps leave 28 ms at start,
        // then 20 ms on healthy Ethernet. The 80 ms recovery limit stays.
        if(!wireless)return new(36,44,80,sbc?3:1,2,sbc?2:1);
        // Wi-Fi can bundle four USB blocks (or four SBC frames). Parity
        // packets cannot be bundled, so shorten the slot under pressure.
        int normal=fec?(sbc?3:2):(sbc?8:3);
        return new(64,96,128,normal,fec?(sbc?2:1):(sbc?10:4),fec||sbc?normal:4){Wireless=true};
    }
}

public sealed class AdaptivePlayback
{
    // One maximum per telemetry period. The second largest recent value
    // rejects isolated scheduling spikes. A real underrun needs no repeat.
    readonly (double At,double Gap,bool Deficit)[] recent=new (double,double,bool)[12];
    int next,count;
    double lastSample,lastBufferChange,lastIntervalChange,lastTransportPressure;
    double wiredProtectionUntil,wiredClusterUntil,lastWiredStall;
    PlaybackSample baseline;
    bool primed;
    public void Reset()=>primed=false;

    public PlaybackAdjustment? Observe(double now,PlaybackSample sample,int buffer,int interval,PlaybackCadence cadence,
        bool autoBuffer,bool autoInterval)
    {
        if(!primed||now<lastSample||now-lastSample>8){
            primed=true;lastSample=lastBufferChange=lastIntervalChange=lastTransportPressure=now;
            next=count=0;wiredProtectionUntil=wiredClusterUntil=lastWiredStall=double.NegativeInfinity;baseline=sample;return null;
        }
        lastSample=now;
        bool loss=sample.Missing>baseline.Missing || sample.Repairs-baseline.Repairs>=2;
        // A pause longer than the entire latency budget cannot be bridged.
        // Re-prime at the live frontier instead of learning the outage.
        bool usable=sample.GapMs>0 && sample.GapMs<cadence.MaximumBuffer;
        bool deficit=usable && sample.Underruns>baseline.Underruns;
        // An isolated, fully covered stall gets one step for one shrink
        // period. Reserve the longer hold for real damage or recurring
        // pressure. Do not learn a stopped source.
        bool protect=!cadence.Wireless && usable && (deficit ||
            sample.GapMs>=12 && sample.DepletionMs is double low &&
            (low>=Math.Max(8,sample.ReadMs) || sample.Repairs>baseline.Repairs || loss));
        if(protect){
            // A cluster of near misses can precede a ~45 ms batch on a
            // busy adapter. Give it a full 52 ms of prefill at 10 ms reads.
            if(now-lastWiredStall<12)wiredClusterUntil=now+65;
            if(deficit || sample.Missing>baseline.Missing || now-lastWiredStall<60)
                wiredProtectionUntil=now+65;
            lastWiredStall=now;
        }
        baseline=sample;
        // A burst can refill the ring just before a long gap.
        // Count how much reserve the callbacks actually consumed. On a
        // real underrun the low-water mark is clipped, so use the full gap.
        double pressureMs=sample.GapMs;
        if(!deficit && sample.DepletionMs is double depletion && double.IsFinite(depletion))
            pressureMs=Math.Clamp(depletion,0,cadence.MaximumBuffer);
        recent[next]=(now,usable?pressureMs:0,deficit);
        next=(next+1)%recent.Length;count=Math.Min(count+1,recent.Length);
        double first=0,second=0,deficitGap=0;
        for(int i=0;i<count;i++){
            var window=recent[i];
            if(now-window.At>=12)continue;
            if(window.Deficit)deficitGap=Math.Max(deficitGap,window.Gap);
            if(window.Gap>=first){second=first;first=window.Gap;}
            else second=Math.Max(second,window.Gap);
        }
        // A single wireless stall gets one immediate increase. Do not use
        // the same historic underrun to raise the target every three seconds.
        double gap=cadence.Wireless ? Math.Max(second,deficit?pressureMs:0) : Math.Max(second,deficitGap);
        double read=Math.Max(1,sample.ReadMs);
        // Match the ring's pre-read reserve. Space left for a refill is
        // counted once. Loss, repairs and overflow alone need no extra PCM.
        int needed=cadence.MinimumBuffer;
        while(needed<cadence.MaximumBuffer && AudioBuffer.AutomaticPrefillMs(needed,read,cadence.Wireless,cadence.BurstReserveMs)<read+gap+2)
            needed+=8;
        // A callback can drain the queue even if packets continued arriving
        // during a scheduling stall. Restore one step immediately in that case.
        if(!cadence.Wireless && now<wiredClusterUntil)
            needed=Math.Max(needed,cadence.MinimumBuffer+32);
        else if(!cadence.Wireless && now<wiredProtectionUntil)
            needed=Math.Max(needed,cadence.MinimumBuffer+16);
        else if(protect)
            needed=Math.Max(needed,cadence.MinimumBuffer+8);
        if(!cadence.Wireless && deficit)needed=Math.Max(needed,buffer+8);
        int nextBuffer=buffer,nextInterval=interval;
        if(autoBuffer){
            if(needed>buffer && (protect || deficit || now-lastBufferChange>=3))
                nextBuffer=Math.Min(needed,buffer+16);
            else if(needed<buffer && now-lastBufferChange>=(cadence.Wireless?5:8))
                nextBuffer=Math.Max(needed,buffer-8);
            nextBuffer=Math.Clamp(nextBuffer,cadence.MinimumBuffer,cadence.MaximumBuffer);
        }

        // Transport and render recovery are independent. Packet loss must
        // never restart the buffer's shrink timer.
        bool pressure=loss || deficit || second>=Math.Max(12,3*cadence.NormalInterval);
        if(pressure)lastTransportPressure=now;
        if(autoInterval && now-lastIntervalChange>=4){
            if(pressure)nextInterval=cadence.StressInterval;
            else if(now-lastTransportPressure>=12)nextInterval=cadence.NormalInterval;
        }
        if(nextBuffer!=buffer)lastBufferChange=now;
        if(nextInterval!=interval)lastIntervalChange=now;
        if(nextBuffer==buffer&&nextInterval==interval)return null;
        string reason=nextBuffer<buffer?"降低播放余量":deficit?"播放余量不足":
            loss?"缺帧或补发增多":pressure||needed>buffer?"近期到包抖动或回调需求增加":"链路稳定";
        return new(nextBuffer,nextInterval,reason);
    }
}
