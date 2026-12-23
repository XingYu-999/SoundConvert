namespace UsbAudioBridge;

public readonly record struct CodecHealth(long Missing,long Underruns,long Gaps,long Expirations);
public enum CodecAdjustment { Keep, Protect, Restore }

// A repaired sequence gap by itself is healthy. Require a render-side symptom
// and recent transport loss before temporarily changing the user's codec.
public sealed class AdaptiveCodecPolicy
{
    bool primed;
    CodecHealth previous;
    double lastSample,lastTransportLoss,windowStart,quietSince,lastRestore=double.NegativeInfinity,holdSeconds=300;
    int incidents;
    long missing;
    public void ResetWindow()=>primed=false;
    public static int ProtectionBitpool(AudioTransportCodec preferred,int configuredPool) =>
        preferred==AudioTransportCodec.Sbc ? Math.Clamp(configuredPool*2/3,SbcDecoder.MinBitpool,32) : 32;
    public CodecAdjustment Observe(double now,CodecHealth current,int rate,double gapMs,bool protectedStream,bool wireless=false)
    {
        if(!primed||now<lastSample||now-lastSample>8){
            primed=true;previous=current;quietSince=lastSample=windowStart=now;lastTransportLoss=double.NegativeInfinity;
            incidents=0;missing=0;return CodecAdjustment.Keep;
        }
        lastSample=now;
        long lost=Math.Max(0,current.Missing-previous.Missing),under=Math.Max(0,current.Underruns-previous.Underruns);
        bool network=current.Gaps>previous.Gaps||current.Expirations>previous.Expirations;
        previous=current;
        if(network)lastTransportLoss=now;
        if(network||lost>0||under>0||gapMs>100)quietSince=now;
        if(protectedStream){
            if(now-quietSince<holdSeconds)return CodecAdjustment.Keep;
            lastRestore=now;ResetWindow();return CodecAdjustment.Restore;
        }
        if(now-windowStart>30){windowStart=now;incidents=0;missing=0;}
        if(now-lastTransportLoss>6 || lost==0&&under==0)return CodecAdjustment.Keep;
        incidents++;missing+=lost;
        // Two lost 4 ms Wi-Fi bundles used to switch the entire session to
        // ordered SBC for five minutes. Require sustained damage or one
        // severe loss before paying the handover and synthesis latency.
        bool sustained=wireless ? incidents>=3 && missing>=rate*.016 : incidents>=2 && missing>=rate*.008;
        if(lost<rate*.032 && !sustained && !(under>=2&&gapMs>150))return CodecAdjustment.Keep;
        holdSeconds=now-lastRestore<60?Math.Min(1200,2*holdSeconds):300;
        ResetWindow();return CodecAdjustment.Protect;
    }
}
