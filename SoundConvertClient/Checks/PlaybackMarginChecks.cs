using System.Buffers.Binary;
namespace UsbAudioBridge.Checks;
static class PlaybackMarginChecks
{
    sealed class ManualClock:TimeProvider
    {
        long timestamp=1;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>timestamp;
        public void SetMilliseconds(int milliseconds)=>timestamp=1+milliseconds*TimeSpan.TicksPerMillisecond;
    }
    public static int Run()
    {
        int count=0;
        void Check(bool ok,string message){if(!ok)throw new Exception(message);count++;}
        {
            // Repeat the observed pattern: an isolated 21 ms pause, then
            // clustered 14–17 ms delays, then a fully queued 45 ms burst.
            var clock=new ManualClock();
            var cadence=PlaybackCadence.For(AudioTransportCodec.Pcm,false,false);
            int cap=cadence.StartupBuffer;
            var b=new AudioBuffer(cap,clock);
            b.SetAutomaticMaximumBufferMs(cap);
            var policy=new AdaptivePlayback();
            var pcm=new byte[192];var render=new float[960];int sent=0;
            for(int ms=0;ms<=105000;ms++){
                clock.SetMilliseconds(ms);
                bool stalled=ms is >=10007 and <10028 or >=59000 and <59014 or
                    >=62000 and <62016 or >=63000 and <63017 or >=100000 and <100045;
                if(!stalled)while(sent<=ms){
                    b.Add(new(0,(uint)sent,(ulong)sent*48,48,pcm));
                    sent++;
                }
                if(ms%10==0)b.Read(render,0,render.Length);
                if(ms%1000!=0)continue;
                var measured=new PlaybackSample(b.TakeFrontierGapMs(),10,b.SteadyUnderruns,b.MissingFrames,b.Overflows,0)
                    {DepletionMs=b.TakePeakDepletionMs()};
                cap=policy.Observe(ms/1000d,measured,cap,1,cadence,true,false)?.BufferMs??cap;
                b.SetAutomaticMaximumBufferMs(cap);
                if(ms==30000)Check(cap==36,"one covered pause must settle back to low latency");
                if(ms==99000)Check(cap>=68 && b.DriftReferenceMs>=55,"cluster provides burst coverage");
            }
            Check(b.OutputUnderruns==0 && b.Resyncs==0 && b.Overflows==0 && b.MissingFrames==0,
                "45 ms delayed batch after clustered near misses remains continuous");
        }
        {
            var clock=new ManualClock();var b=new AudioBuffer(36,clock);b.SetAutomaticMaximumBufferMs(36);
            var render=new float[960];var pcm=new byte[192];
            void Fill(uint start,uint end){for(uint i=start;i<end;i++)b.Add(new(0,i,i*48,48,pcm));}
            Fill(0,20);b.Read(render,0,render.Length);
            Check(b.TargetFrames==20*48&&b.RenderedFrames==480,"wired steady prefill is 20 ms at 10 ms demand");
            clock.SetMilliseconds(10);b.Read(render,0,render.Length);
            Check(b.OutputUnderruns==1&&b.TakePeakDepletionMs()>=9.9,"wired depletion sampled on starvation");
            Fill(20,30);b.Read(render,0,render.Length);
            Check(b.TargetFrames>20*48&&b.RenderedFrames==480,"wired re-prime leaves extra coverage");
            Fill(30,40);b.Read(render,0,render.Length);Fill(40,50);b.Read(render,0,render.Length);
            Check(b.OutputUnderruns==1&&b.TargetFrames==20*48&&b.Overflows==0&&b.RenderedFrames==1440,
                "wired single-stall recovery returns to the low target");
        }
        {
            var bt=PlaybackCadence.Bluetooth;
            var buffer=new AudioBuffer(bt.StartupBuffer,new ManualClock());
            buffer.SetAutomaticMaximumBufferMs(bt.StartupBuffer,bt.Wireless,bt.BurstReserveMs);
            var data=new byte[192];
            for(uint i=0;i<80;i++)buffer.Add(new(0,i,i*48,48,data));
            buffer.Read(new float[960],0,960);
            Check(buffer.RenderedFrames==480&&buffer.TargetFrames==80*48,"RFCOMM reserves space without waiting for the full cap");
            for(uint i=80;i<144;i++)buffer.Add(new(0,i,i*48,48,data));
            Check(buffer.Overflows==0,"RFCOMM burst stays within the reserve");
            buffer.SetAutomaticMaximumBufferMs(bt.StartupBuffer,wireless:true);
            Check(buffer.ConservativePrefillMs==112,"Wi-Fi has its own reserve after a route change");
        }
        {
            var clock=new ManualClock();
            var buffer=new AudioBuffer(88,clock);
            buffer.SetAutomaticMaximumBufferMs(88,wireless:true);
            var render=new float[960];
            var pcm=new byte[192];
            for(uint i=0;i<60;i++)buffer.Add(new(0,i,i*48,48,pcm));
            buffer.Read(render,0,render.Length);
            Check(buffer.TargetFrames==56*48&&buffer.RenderedFrames==480,"Wi-Fi starts at a shorter prefill than its cap");
            clock.SetMilliseconds(10);
            buffer.Read(render,0,render.Length);
            Check(buffer.TakePeakDepletionMs() is >=9.9 and <=10.1 && buffer.TakePeakDepletionMs()==null,
                "Wireless low water measurement is per sample window");
            buffer.Add(new(0,0,0,48,pcm,TimelineId:2));
            Check(buffer.TakePeakDepletionMs()==null,"A new USB timeline resets wireless pressure");
            buffer.SetAutomaticMaximumBufferMs(88);
            Check(buffer.ConservativePrefillMs==72,"Wired automatic reserve is independent");
        }
        {
            var clock=new ManualClock();
            var buffer=new AudioBuffer(96,clock);
            buffer.SetAutomaticMaximumBufferMs(96,wireless:true);
            var render=new float[960];var pcm=new byte[192];
            void Fill(uint first,uint end){for(uint i=first;i<end;i++)buffer.Add(new(0,i,i*48,48,pcm));}
            Fill(0,70);
            for(int i=0;i<7;i++){clock.SetMilliseconds(i*10);buffer.Read(render,0,render.Length);}
            Check(buffer.OutputUnderruns==1&&buffer.TargetFrames==64*48,"Wireless startup and single stall");
            Fill(70,128);buffer.Read(render,0,render.Length);
            Check(buffer.TargetFrames==74*48&&buffer.RenderedFrames==6*480,"Re-prime covers one additional callback");
            Fill(128,138);buffer.Read(render,0,render.Length);
            buffer.Read(render,0,render.Length);
            Check(buffer.TargetFrames==64*48&&buffer.RenderedFrames==8*480&&buffer.Overflows==0,
                "Wireless rebuffer margin must not permanently inflate the target");
        }
        foreach(var scenario in new[]{(Capacity:40,Gap:12,Floor:21.5),(Capacity:80,Gap:30,Floor:56d),(Capacity:80,Gap:43,Floor:56d)})
        {
            var clock=new ManualClock();var buffer=new AudioBuffer(scenario.Capacity,clock);float[] output=new float[960];ulong index=0;int nextInput=0;
            Check(buffer.ConservativePrefillMs==scenario.Floor,"larger capacity reserves a visible initial margin");
            for(int ms=0;ms<=6000;ms++)
            {
                clock.SetMilliseconds(ms);
                if(ms<3850||ms>=3850+scenario.Gap)
                    while(nextInput<=ms)
                    {
                        byte[] pcm=new byte[192];for(int f=0;f<48;f++){BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(f*4),(short)(2600*Math.Sin(2*Math.PI*440*(index+(ulong)f)/48000)));BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(f*4+2),(short)(1600*Math.Sin(2*Math.PI*880*(index+(ulong)f)/48000)));}
                        buffer.Add(new AudioPacket(0,(uint)(index/48),index,48,pcm));index+=48;nextInput++;
                    }
                if(ms%10==0)buffer.Read(output,0,output.Length);
            }
            Check(buffer.OutputUnderruns==0,"conservative margin absorbs a later unobserved scheduling gap");
            Check(buffer.MissingFrames==0&&buffer.Resyncs==0&&buffer.Overflows==0,"gap recovery preserves timeline without reset");
            Check(buffer.TargetFrames>=scenario.Floor*48&&buffer.BufferedMs<=scenario.Capacity,"target respects floor and explicit capacity");
        }
        var low=new AudioBuffer(20,PlaybackTimingChecks.FrozenTime);low.Read(new float[960],0,960);Check(low.ConservativePrefillMs==0&&low.TargetFrames==576,"default 20ms remains the optional low-latency policy");
        foreach(int initialMs in new[]{12,19})
        {
            var startupClock=new ManualClock();var startup=new AudioBuffer(20,startupClock);ulong si=0;var render=new float[960];
            void Feed(){startup.Add(new AudioPacket(0,(uint)(si/48),si,48,new byte[192]));si+=48;}
            for(int ms=0;ms<initialMs;ms++)Feed();startup.Read(render,0,render.Length);
            Check(startup.DriftReferenceMs<=13&&startup.DriftReferenceMs>=12,"startup selects target plus at most one packet, independent of initial overshoot");
            long discarded=startup.PrefillTrimmedSourceFrames;
            for(int ms=1;ms<=60000;ms++){startupClock.SetMilliseconds(ms);Feed();if(ms%10==0)startup.Read(render,0,render.Length);}
            Check(Math.Abs(startup.DriftPpm)<1e-6&&startup.BufferedMs<=3.001,"overshoot does not remain as oscillator reference");
            Check(startup.PrefillTrimmedSourceFrames==discarded&&startup.OutputUnderruns==0&&startup.Overflows==0&&startup.Resyncs==0,"active playback never discards frames to chase startup target");
            Check(discarded==(initialMs==19?6*48:0),"startup discard is explicit and source-frame accurate");
        }
        // Five-ms delivery batches plus a small real clock mismatch must not
        // pin a restarted low-latency stream against its hard capacity.
        var batchedClock=new ManualClock();var batched=new AudioBuffer(20,batchedClock);ulong sample=0;int delivered=0;float[] block=new float[960];
        for(int ms=0;ms<=30000;ms++){
            batchedClock.SetMilliseconds(ms);int generated=(int)Math.Floor(ms*1.0001);
            if(ms%5==0)while(delivered<generated){batched.Add(new AudioPacket(0,(uint)delivered,sample,48,new byte[192]));sample+=48;delivered++;}
            if(ms%10==0)batched.Read(block,0,block.Length);
        }
        Check(batched.OutputUnderruns==0&&batched.Overflows==0&&batched.Resyncs==0,"20ms batches with +100ppm keep capacity headroom");
        Check(batched.PrefillTrimmedSourceFrames>0&&batched.RenderedFrames>29*48000,"only startup selects a fresh bounded prefill point");
        // A wired adapter may deliver a whole batch several ms before every
        // render callback. Exercise both clock directions at that fixed phase.
        foreach (int skewPpm in new[] { -300, 300 })
        {
            var clock = new ManualClock();
            var buffer = new AudioBuffer(40, clock);
            var pcm = new byte[192];
            var output = new float[960];
            uint packets = 0;
            for (int ms = 0; ms < 120000; ms += 10)
            {
                clock.SetMilliseconds(ms);
                long generated = (long)ms * (1000000 + skewPpm) / 1000000;
                while (packets < generated)
                {
                    buffer.Add(new AudioPacket(0, packets, (ulong)packets * 48, 48, pcm));
                    packets++;
                }
                clock.SetMilliseconds(ms + 5);
                buffer.Read(output, 0, output.Length);
            }
            Console.WriteLine($"Batched playback {skewPpm} ppm: corrected={buffer.DriftPpm:F1} ppm, underruns={buffer.OutputUnderruns}, overflows={buffer.Overflows}, resyncs={buffer.Resyncs}");
            Check(buffer.OutputUnderruns == 0 && buffer.Overflows == 0 && buffer.Resyncs == 0 &&
                buffer.PermanentGapSourceFrames == 0 && buffer.RenderedFrames >= 119 * 48000 &&
                Math.Sign(buffer.DriftPpm) == Math.Sign(skewPpm), "clock tracking between delivery batches " + skewPpm);
        }
        // A delivery pause longer than the playable reserve can cause one
        // real underrun. Recovery must not pin ANY capacity against its cap.
        foreach(var rates in new[]{(Source:48000,Output:96000),(Source:96000,Output:48000)})
        {
            var recoveryClock=new ManualClock();var recovery=new AudioBuffer(80,recoveryClock,rates.Output);
            var format=new AudioFormat(rates.Source,16);int sent=0;ulong si=0;float[] render=new float[rates.Output/100*2];
            long settledResyncs=0,settledUnder=0,settledRendered=0;
            for(int ms=0;ms<=15000;ms++)
            {
                recoveryClock.SetMilliseconds(ms);int generated=(int)Math.Floor(ms*1.0001);
                if(ms%5==0&&(ms<3850||ms>=3925))while(sent<generated)
                {recovery.Add(new AudioPacket(0,(uint)sent,si,(ushort)format.PacketFrames,new byte[format.PacketFrames*4],format,1));si+=(uint)format.PacketFrames;sent++;}
                if(ms%10==0)recovery.Read(render,0,render.Length);
                if(ms==4500){settledResyncs=recovery.Resyncs;settledUnder=recovery.OutputUnderruns;settledRendered=recovery.RenderedFrames;}
            }
            Check(settledUnder>0,"long delivery pause exercises genuine rebuffering");
            Check(recovery.Resyncs==settledResyncs&&recovery.OutputUnderruns==settledUnder,"80ms recovery stops recurring overflow/reset "+rates);
            Check(recovery.RenderedFrames-settledRendered>=10*rates.Output&&recovery.BufferedMs<=80,"recovered stream resumes bounded continuous playback "+rates);
            Check(recovery.MissingFrames==0&&recovery.PermanentGapSourceFrames==0,"recovery does not invent source loss "+rates);
        }
        {
            var clock=new ManualClock();var buffer=new AudioBuffer(160,clock);
            var pcm=new byte[192];Array.Fill(pcm,(byte)20);var output=new float[960];ulong index=0;
            long silence=0,trim=0;double maximumSlew=0;
            for(int ms=0;ms<=45000;ms++){
                clock.SetMilliseconds(ms);
                buffer.Add(new AudioPacket(0,(uint)(index/48),index,48,pcm));index+=48;
                if(ms==1000){silence=buffer.OutputSilenceFrames;trim=buffer.PrefillTrimmedSourceFrames;buffer.SetAutomaticMaximumBufferMs(320);}
                if(ms==5000)buffer.SetAutomaticMaximumBufferMs(112);
                if(ms%10==0){buffer.Read(output,0,output.Length);maximumSlew=Math.Max(maximumSlew,Math.Abs(buffer.ReserveSlewPpm));}
            }
            Check(buffer.OutputSilenceFrames==silence && buffer.PrefillTrimmedSourceFrames==trim &&
                buffer.MissingFrames==0&&buffer.Overflows==0&&buffer.OutputUnderruns==0,"automatic resize preserves playing samples and adds no silent callbacks");
            Check(maximumSlew is >0 and <=2500 && buffer.MaximumBufferMs==112,"automatic shrink converges within the slew limit");
        }
        {
            var clock=new ManualClock();var b=new AudioBuffer(80,clock);
            byte[] pcm=new byte[192];var render=new float[960];
            b.SetAutomaticMaximumBufferMs(80);
            for(int ms=0;ms<=30000;ms++){
                clock.SetMilliseconds(ms);
                b.Add(new AudioPacket(0,(uint)ms,(ulong)ms*48,48,pcm));
                if(ms==1000)b.SetAutomaticMaximumBufferMs(40);
                if(ms%10==0)b.Read(render,0,render.Length);
            }
            Check(b.MaximumBufferMs==40&&b.BufferedMs<28&&b.OutputUnderruns==0&&b.Overflows==0&&
                b.PrefillTrimmedSourceFrames==0,"live wired shrink lowers real occupancy without a rebuffer");
            for(int ms=30001;ms<=30400;ms++)
                b.Add(new AudioPacket(0,(uint)ms,(ulong)ms*48,48,pcm));
            Check(b.MaximumBufferMs==40&&b.BufferedMs<=40&&b.OverflowDroppedFrames>0,
                "stalled render plus catch-up burst cannot bypass the automatic limit");
            long before=b.RenderedFrames;
            b.Read(render,0,render.Length);
            Check(b.RenderedFrames>before&&b.MissingFrames==0,"bounded burst recovers at live frontier");
        }
        {
            var clock=new ManualClock();var b=new AudioBuffer(240,clock);byte[] pcm=new byte[192];float[] outSamples=new float[960];
            long silent=0;ulong wire=0,timeline=1;
            for(int ms=0;ms<1750;ms++){
                clock.SetMilliseconds(ms);
                if(ms==750)silent=b.OutputSilenceFrames;
                if(ms==830)timeline=2;
                var p=new AudioPacket(0,(uint)ms,wire,48,pcm,AudioFormat.Pcm16,timeline);wire+=48;
                if(ms==830)b.ContinueWithCodec(p,1);
                if(ms<800||ms>=830)b.Add(p);
                if(ms%10==0)b.Read(outSamples,0,960);
            }
            Check(b.CodecHandovers==1&&b.HandoverSkippedFrames==30*48&&b.OutputSilenceFrames==silent&&
                b.MissingFrames==0&&b.Resyncs==0,"codec renegotiation drains queued PCM and joins verified USB timeline");
            b.Add(new AudioPacket(0,0,0,48,pcm,AudioFormat.Pcm16,3));
            Check(b.Resyncs==1,"a real USB generation change still resets a spliced timeline");
        }
        return count+ConservativeStartupChecks.Run();
    }
}
