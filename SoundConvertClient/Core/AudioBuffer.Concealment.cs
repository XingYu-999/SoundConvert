namespace UsbAudioBridge;

public sealed partial class AudioBuffer
{
    public long ShortageExpansions, ExpandedSourceFrames;
    long lastExpansionAt;

    // A callback can be just short of the FIR lookahead during a network
    // stall. Find a correlated stereo overlap, then consume a few fewer
    // real samples this time. Never cross a hole or reuse a previous stream.
    int FindExpansion(int shortage,int demand)
    {
        int rate=sourceFormat.SampleRate;
        int limit=Math.Min(demand/2,rate*6/1000);
        int minimum=Math.Max(shortage+1,rate/1000);
        int overlap=Math.Min(rate/500,demand/4);
        if(limit<minimum || overlap<8 || position<limit+filter.History ||
            RenderedFrames-lastExpansionAt<OutputSampleRate/4)return 0;
        ulong start=origin+(ulong)position;
        if(start-segmentStart<(uint)(limit+filter.History) || maxEnd-start<(uint)(overlap+filter.LookAhead))return 0;
        for(ulong i=start-(uint)(limit+filter.History);i<start+(uint)(overlap+filter.LookAhead);i++)
            if(!Has(i)||concealed[(int)(i&ringMask)])return 0;

        int stride=Math.Max(1,rate/24000);
        double power=0;
        for(int i=0;i<overlap;i+=stride){
            double l=Source(start+(uint)i,0),r=Source(start+(uint)i,1);
            power+=l*l+r*r;
        }
        if(power<1e-6)return 0;
        double bestError=.08*power;
        int best=0;
        for(int lag=minimum;lag<=limit;lag+=Math.Max(1,rate/48000)){
            double error=0;
            for(int i=0;i<overlap && error<bestError;i+=stride){
                ulong at=start+(uint)i;
                double l=Source(at,0)-Source(at-(uint)lag,0);
                double r=Source(at,1)-Source(at-(uint)lag,1);
                error+=l*l+r*r;
            }
            if(error<bestError){bestError=error;best=lag;}
            if(error==0)break;
        }
        return best;
    }

    // Search at most 12 ms of contiguous, original PCM. Compare both sides
    // of a short gap, with one shared offset to preserve stereo phase.
    int MatchHistory(ulong first, ulong after, int length)
    {
        int rate=sourceFormat.SampleRate, flank=rate/2000;
        if(maxEnd-after<(uint)flank)return 0;
        int history=0;
        while(history<rate*12/1000+flank && (ulong)history<first-segmentStart)
        {
            ulong index=first-1-(uint)history;
            if(!Has(index)||concealed[(int)(index&ringMask)])break;
            history++;
        }
        int minLag=length+flank, maxLag=history-flank;
        if(maxLag<minLag)return 0;
        for(uint i=0;i<flank;i++)
            if(!Has(after+i)||concealed[(int)((after+i)&ringMask)])return 0;

        // Coarse comparison has a bounded sample count even for 192 kHz.
        int stride=Math.Max(1,rate/48000);
        double power=0, peak=0;
        for(int i=0;i<flank;i+=stride)
        {
            for(int ch=0;ch<2;ch++){
                double x=Source(first-1-(uint)i,ch), y=Source(after+(uint)i,ch);
                power+=x*x+y*y;
                peak=Math.Max(peak,Math.Max(Math.Abs(x),Math.Abs(y)));
            }
        }
        if(power<1e-6)return 0;
        int best=0;
        double limit=.04*power;
        for(int lag=minLag;lag<=maxLag;lag+=stride)
        {
            double error=0;
            for(int i=0;i<flank && error<limit;i+=stride)
            {
                ulong beforeIndex=first-1-(uint)i, afterIndex=after+(uint)i;
                for(int ch=0;ch<2;ch++){
                    double x=Source(beforeIndex,ch)-Source(beforeIndex-(uint)lag,ch);
                    double y=Source(afterIndex,ch)-Source(afterIndex-(uint)lag,ch);
                    error+=x*x+y*y;
                }
            }
            if(error<limit){best=lag;limit=error;}
            if(error==0)break;
        }
        if(best==0)return 0;
        // A transient between two matching quiet flanks must not be replayed.
        for(ulong at=first-(uint)best;at<after-(uint)best;at++)
            if(Math.Max(Math.Abs(Source(at,0)),Math.Abs(Source(at,1)))>1.5*peak)return 0;
        return best;
    }

    double MatchedSample(ulong copy,int channel,ulong first,ulong after,int lag,
        double beforeSample,double afterSample,double a,double b)
    {
        // Remove any small boundary mismatch over a quarter millisecond.
        double value=Source(copy,channel);
        if(a>0)value+=a*(beforeSample-Source(first-1-(uint)lag,channel));
        if(b>0)value+=b*(afterSample-Source(after-(uint)lag,channel));
        return Math.Clamp(value,-1,1);
    }
}
