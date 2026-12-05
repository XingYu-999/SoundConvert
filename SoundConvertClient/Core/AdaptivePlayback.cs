namespace UsbAudioBridge;

public readonly record struct PlaybackSample(double GapMs,double ReadMs,long Underruns,long Missing,long Overflows,long Repairs);
public readonly record struct PlaybackAdjustment(int BufferMs,int IntervalMs,string Reason);

public readonly record struct PlaybackCadence(int MinimumBuffer,int StartupBuffer,int MaximumBuffer,
    int NormalInterval,int StressInterval,int StartupInterval)
{
    public static PlaybackCadence For(AudioTransportCodec codec,bool fec,bool wireless)
    {
        bool sbc=codec==AudioTransportCodec.Sbc;
        // W5500 still sends individual packets. A 2 ms slot gives delayed
        // USB blocks one extra millisecond before expiry. Return to 1 ms
        // for minimum packet residence time on a healthy PCM/IMA link.
        if(!wireless)return new(40,56,80,sbc?3:1,2,2);
        // Wi-Fi can bundle four USB blocks (or four SBC frames). Parity
        // packets cannot be bundled, so shorten the slot under pressure.
        int normal=fec?(sbc?3:2):(sbc?8:3);
        return new(64,96,128,normal,fec?(sbc?2:1):(sbc?10:4),normal);
    }
}

public sealed class AdaptivePlayback
{
    // One maximum per telemetry period. The second largest recent value
    // rejects isolated scheduling spikes. A real underrun needs no repeat.
    readonly (double At,double Gap,bool Deficit)[] recent=new (double,double,bool)[12];
    int next,count;
    double lastSample,lastBufferChange,lastIntervalChange,lastTransportPressure;
    PlaybackSample baseline;
    bool primed;
    public void Reset()=>primed=false;

    public PlaybackAdjustment? Observe(double now,PlaybackSample sample,int buffer,int interval,PlaybackCadence cadence,
        bool autoBuffer,bool autoInterval)
    {
        if(!primed||now<lastSample||now-lastSample>8){
            primed=true;lastSample=lastBufferChange=lastIntervalChange=lastTransportPressure=now;
            next=count=0;baseline=sample;return null;
        }
        lastSample=now;
        bool loss=sample.Missing>baseline.Missing || sample.Repairs-baseline.Repairs>=2;
        // A pause longer than the entire latency budget cannot be bridged.
        // Re-prime at the live frontier instead of learning the outage.
        bool usable=sample.GapMs>0 && sample.GapMs<cadence.MaximumBuffer;
        bool deficit=usable && sample.Underruns>baseline.Underruns;
        baseline=sample;
        recent[next]=(now,usable?sample.GapMs:0,deficit);
        next=(next+1)%recent.Length;count=Math.Min(count+1,recent.Length);
        double first=0,second=0,deficitGap=0;
        for(int i=0;i<count;i++){
            var window=recent[i];
            if(now-window.At>=12)continue;
            if(window.Deficit)deficitGap=Math.Max(deficitGap,window.Gap);
            if(window.Gap>=first){second=first;first=window.Gap;}
            else second=Math.Max(second,window.Gap);
        }
        double gap=Math.Max(second,deficitGap);
        double read=Math.Max(1,sample.ReadMs);
        // Match the ring's pre-read reserve. Space left for a refill is
        // counted once. Loss, repairs and overflow alone need no extra PCM.
        int needed=cadence.MinimumBuffer;
        while(needed<cadence.MaximumBuffer && AudioBuffer.AutomaticPrefillMs(needed,read)<read+gap+2)
            needed+=8;
        int nextBuffer=buffer,nextInterval=interval;
        if(autoBuffer){
            if(needed>buffer && (deficit || now-lastBufferChange>=3))
                nextBuffer=Math.Min(needed,buffer+16);
            else if(needed<buffer && now-lastBufferChange>=8)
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
