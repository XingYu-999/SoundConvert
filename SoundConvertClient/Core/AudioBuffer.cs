namespace UsbAudioBridge;

/// <summary>Bounded source-index buffer, ratio-aware sinc ASRC and explicit short loss concealment.</summary>
public sealed partial class AudioBuffer
{
    readonly int Capacity;
    readonly ulong ringMask;
    readonly object gate = new();
    public AudioLevelMeter LevelMeter{get;}=new();uint meterGeneration;
    readonly TimeProvider clock;
    readonly float[] samples;
    readonly ulong[] tags;
    readonly bool[] valid, concealed;
    readonly DriftController drift = new();
    readonly ClockAssistController clockAssist;
    readonly ArrivalTiming arrival = new();
    readonly SourceClockObserver sourceClock = new();
    readonly AudioTiming readTiming=new(),addTiming=new(),readWait=new(),addWait=new();
    readonly float[] workLeft,workRight;
    readonly int[] workIncomplete;
    readonly List<AudioUnderrunEvent> underrunEvents = new();
    AudioFormat sourceFormat = AudioFormat.Pcm16;
    SincFilter.Bank filter;
    bool initialized, playing, overflowSinceLastRead;
    double position, ppm, gainCurrent,driftReferenceFrames;
    double lastLeft, lastRight, previousDeltaLeft, previousDeltaRight, tailLeft, tailRight;
    int tailRemaining, fadeInRemaining;
    long currentBurstFrames, lastPacket, firstPacketTimestamp, firstPlaybackTimestamp;
    long maximumReadTicks, readDeadlineMisses;
    ulong origin, maxEnd, segmentStart, timeline, lastDriftFrontier;
    int targetFrames = 192;
    int? automaticCap;
    bool movingReserve, wirelessReserve;
    int rebufferFloor,burstReserveMs;
    double? peakDepletionMs;
    public double? TakePeakDepletionMs()
    {
        lock(gate){var value=peakDepletionMs;peakDepletionMs=null;return value;}
    }
    double reserveSlewPpm,frontierGapMs;
    long lastFrontierAt;
    public double ReserveSlewPpm { get { lock(gate)return reserveSlewPpm; } }
    public double TakeFrontierGapMs(){lock(gate){double gap=frontierGapMs;frontierGapMs=0;return gap;}}
    float monitorGain = 1;
    bool monitorMute;
    int MaximumFrames => MaximumBufferMs * sourceFormat.SampleRate / 1000;
    double FramesPerMs => sourceFormat.SampleRate / 1000d;
    double NominalStep => sourceFormat.SampleRate / (double)OutputSampleRate;
    int FadeFrames => Math.Max(1, OutputSampleRate / 500);

    public AudioBuffer(int maximumBufferMs = 20, TimeProvider? timeProvider = null, int outputSampleRate = 48000,ResamplerQuality quality=ResamplerQuality.Balanced)
    {
        if (maximumBufferMs is < 4 or > 500) throw new ArgumentOutOfRangeException(nameof(maximumBufferMs));
        // Cover the full 192 kHz source timeline plus FIR and packet headroom.
        Capacity = 131072; // Allow the cap to change without reallocating on an audio thread.
        ringMask = (uint)(Capacity-1);
        samples = new float[Capacity*2]; tags = new ulong[Capacity];
        valid = new bool[Capacity]; concealed = new bool[Capacity];
        workLeft = new float[Capacity]; workRight = new float[Capacity]; workIncomplete = new int[Capacity+1];
        if (outputSampleRate is < 8000 or > 384000) throw new ArgumentOutOfRangeException(nameof(outputSampleRate));
        clock = timeProvider ?? TimeProvider.System; MaximumBufferMs = maximumBufferMs; OutputSampleRate = outputSampleRate;Quality=quality;
        clockAssist = new(drift);
        SincFilter.Prewarm(outputSampleRate,quality);
        filter = SincFilter.ForRates(sourceFormat.SampleRate, OutputSampleRate,Quality);
    }
    public AudioFormat SourceFormat { get { lock (gate) return sourceFormat; } }
    public int OutputSampleRate { get; }
    public int MaximumBufferMs { get; private set; }
    bool spliced;
    ulong wireAnchor,ringAnchor;
    int spliceFade;
    float spliceLeft,spliceRight;
    public long CodecHandovers {get;private set;}
    public long HandoverSkippedFrames {get;private set;}

    // The caller has verified the same USB generation on the same live control
    // session. Play the old tail and join the first new samples at its end.
    public void ContinueWithCodec(AudioPacket first,ulong expectedOldTimeline)
    {
        lock(gate){
            if(!initialized||timeline!=expectedOldTimeline||sourceFormat!=first.Format||maxEnd==0)return;
            ulong previousEnd=spliced&&maxEnd>=ringAnchor?wireAnchor+(maxEnd-ringAnchor):maxEnd;
            wireAnchor=Math.Max(first.SampleIndex,previousEnd);
            ringAnchor=maxEnd;timeline=first.TimelineId;spliced=true;CodecHandovers++;
            HandoverSkippedFrames+=(long)(wireAnchor-previousEnd);
            spliceFade=Math.Max(1,sourceFormat.SampleRate/1000);
            spliceLeft=(float)Source(maxEnd-1,0);spliceRight=(float)Source(maxEnd-1,1);
            arrival.Reset();sourceClock.Reset();lastPacket=lastFrontierAt=0;currentBurstFrames=0;
        }
    }
    public void SetAutomaticMaximumBufferMs(int ms) => SetAutomaticMaximumBufferMs(ms,false);
    public void SetAutomaticMaximumBufferMs(int ms,bool wireless,int extraBurstMs=0)
    {
        if(extraBurstMs is <0 or >500)throw new ArgumentOutOfRangeException(nameof(extraBurstMs));
        if(ms is <4 or >500)throw new ArgumentOutOfRangeException(nameof(ms));
        lock(gate){
            if(automaticCap==ms && wirelessReserve==wireless&&burstReserveMs==extraBurstMs)return;
            movingReserve=initialized&&(movingReserve||ms!=MaximumBufferMs||wirelessReserve!=wireless||burstReserveMs!=extraBurstMs);
            wirelessReserve=wireless;burstReserveMs=extraBurstMs;
            automaticCap=ms;
            if(ms>MaximumBufferMs || !initialized)MaximumBufferMs=ms;
        }
    }
    public void SetMaximumBufferMs(int ms)
    {
        if(ms is <4 or >500)throw new ArgumentOutOfRangeException(nameof(ms));
        lock(gate)
        {
            automaticCap=null;wirelessReserve=false;burstReserveMs=0;movingReserve=false;reserveSlewPpm=0;rebufferFloor=0;
            if(ms==MaximumBufferMs)return;
            int old=MaximumBufferMs;
            MaximumBufferMs=ms;
            if(!initialized)return;
            double level=(maxEnd-origin)-position;
            // Re-prime once when growing the reserve. On a decrease retain the
            // newest PCM and fade the boundary rather than overflowing on arrival.
            if(ms<old && level>MaximumFrames)
            {
                long trim=(long)Math.Ceiling(level-MaximumFrames);
                position+=trim; PrefillTrimmedSourceFrames+=trim;
            }
            playing=false;drift.Reset();clockAssist.Reset();ppm=0;BeginTransition();
        }
    }
    public ResamplerQuality Quality{get;}
    public int FilterTaps=>filter.Taps;
    public double LookAheadMs=>filter.LookAhead/FramesPerMs;
    public double DriftReferenceMs=>driftReferenceFrames/FramesPerMs;
    public double ArrivalJitterMs=>arrival.JitterMs;
    public double ShadowClockPpm=>sourceClock.Ppm;
    public bool ShadowClockConfident=>sourceClock.Confident;
    public object TimingSnapshot()=>new{read=readTiming.Snapshot(),add=addTiming.Snapshot(),read_lock_wait=readWait.Snapshot(),add_lock_wait=addWait.Snapshot(),window="latest 2048 observations; read starts after one rendered second"};
    public int TargetFrames => targetFrames;
    public double ConservativePrefillMs=>ConservativePrefill(MaximumBufferMs);
    // Leave space above the target for a coalesced Wi-Fi burst. Otherwise
    // a late first delivery can pin playback against the overflow limit.
    internal static double AutomaticPrefillMs(int cap,double readMs,bool wireless=false,int extraBurstMs=0) =>
        Math.Max(0,cap-Math.Max(16,readMs+6)-(wireless?16:0)-extraBurstMs);
    double ConservativePrefill(int cap)
    {
            if(automaticCap.HasValue)return AutomaticPrefillMs(cap,CurrentReadFrames*1000d/OutputSampleRate,wirelessReserve,burstReserveMs);
            if(cap<40)return 0;
            // An 80 ms cap previously prefilled only ~41 ms, insufficient for
            // the measured 42.8 ms delivery pause. Use the selected margin,
            // retaining room for a whole Windows refill (observed 22 ms),
            // FIR lookahead and a packet. This never changes the hard cap.
            double refillMs=LargestReadFrames*1000d/OutputSampleRate;
            double headroomMs=Math.Max(cap>300?64:24,refillMs+LookAheadMs+1);
            return Math.Min(cap,Math.Max(cap/2d+1.5,cap-headroomMs));
    }

    void FollowAutomaticReserve(double level,int demand)
    {
        if(automaticCap is not int goal)return;
        // This is the level BEFORE consuming a callback. Adding demand
        // again here made some smaller limits impossible to commit.
        if(goal<MaximumBufferMs && (!playing ||
            Math.Max(level,driftReferenceFrames)+4*FramesPerMs<=goal*FramesPerMs))
            MaximumBufferMs=goal;
        if(!playing){reserveSlewPpm=0;return;}
        if(!movingReserve)return;
        double target=Math.Max(demand+filter.LookAhead,ConservativePrefill(goal)*FramesPerMs+demand*.5);
        double errorMs=(driftReferenceFrames-target)/FramesPerMs;
        double desired=Math.Abs(errorMs)<=1?0:Math.Clamp(errorMs*350,-2500,2500);
        double ramp=1500d*CurrentReadFrames/OutputSampleRate;
        reserveSlewPpm+=Math.Clamp(desired-reserveSlewPpm,-ramp,ramp);
        if(desired==0 && reserveSlewPpm==0 && MaximumBufferMs==goal)movingReserve=false;
    }
    public int LargestReadFrames { get; private set; }
    public int CurrentReadFrames { get; private set; }
    public long OversizedReadCallbacks { get; private set; }
    public bool OutputDemandTooLarge { get; private set; }
    public double MaximumArrivalGapMs { get; private set; }
    public long MaximumArrivalBurstFrames { get; private set; }
    public double RequiredPrefillMs { get; private set; }
    public double RecommendedBufferMs { get; private set; }
    public bool BufferConfigurationInsufficient => RequiredPrefillMs > MaximumBufferMs || OutputDemandTooLarge;
    public bool CapacityBelowRecommendation => RecommendedBufferMs > MaximumBufferMs;
    public float Gain { get => Volatile.Read(ref monitorGain); set => Volatile.Write(ref monitorGain, value); }
    public bool Mute { get => Volatile.Read(ref monitorMute); set => Volatile.Write(ref monitorMute, value); }
    public long MissingFrames, Duplicates, Late, Overflows, Resyncs;
    public long Initializations, OutputCallbacks, OutputUnderruns, OutputSilenceFrames;
    public long BufferingCallbacks, RebufferCount, InterpolationIncompleteFrames;
    public long OutputFramesRequested, RenderedFrames, StartupUnderruns, SteadyUnderruns, OverflowDroppedFrames;
    public long ConcealedSourceFrames, ConcealedOutputFrames, BoundaryFadeFrames, FormatChanges, ConflictingOverlapFrames;
    public long RepairedBeforePlaybackFrames, WaveformConcealedFrames;
    public long PrefillTrimmedSourceFrames;
    public long LateSourceFrames,PermanentGapSourceFrames,CommittedSourceFrames;
    public double MaximumOutputStep { get; private set; }
    public double MaximumOutputSecondDifference { get; private set; }
    public long OutputStepsOverQuarterScale { get; private set; }
    public double MaximumReadDurationUs => Interlocked.Read(ref maximumReadTicks) * 1_000_000d / System.Diagnostics.Stopwatch.Frequency;
    public long ReadDeadlineMisses => Interlocked.Read(ref readDeadlineMisses);
    public AudioUnderrunEvent[] UnderrunEvents { get { lock (gate) return underrunEvents.ToArray(); } }
    public double DriftPpm => ppm;
    public void SetClockAssistInput(ClockObservationMode mode, bool qualified, double feedforwardPpm, string? reason = null)
    { lock (gate) clockAssist.SetInput(mode, qualified, feedforwardPpm, reason); }
    public ClockAssistSnapshot ClockAssistSnapshot { get { lock (gate) return clockAssist.Snapshot(); } }
    public double BufferedMs { get { lock (gate) return initialized ? Math.Max(0, (maxEnd - origin) - position) / FramesPerMs : 0; } }

    public void Add(AudioPacket packet)
    {
        packet.Format.Validate();
        if (packet.Pcm.Length != packet.Frames * packet.Format.BytesPerFrame || packet.SampleIndex > ulong.MaxValue - packet.Frames)
            throw new InvalidDataException("Invalid PCM range");
        if (packet.Frames == 0) return;
        long addStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        lock (gate)
        {
            addWait.Record(System.Diagnostics.Stopwatch.GetTimestamp()-addStarted);
            long now = clock.GetTimestamp();
            bool changed = sourceFormat != packet.Format || initialized && timeline != packet.TimelineId;
            ulong indexStart=packet.SampleIndex;
            if(changed)spliced=false;
            if(spliced){
                if(indexStart>=wireAnchor){
                    ulong offset=indexStart-wireAnchor;
                    if(offset>ulong.MaxValue-ringAnchor || ringAnchor+offset>ulong.MaxValue-packet.Frames)return;
                    indexStart=ringAnchor+offset;
                }else{
                    ulong back=wireAnchor-indexStart;
                    if(back>ringAnchor)return;
                    indexStart=ringAnchor-back;
                }
            }
            if (changed)
            {
                sourceFormat = packet.Format; filter = SincFilter.ForRates(sourceFormat.SampleRate, OutputSampleRate,Quality);
                if(MaximumFrames+filter.History+filter.LookAhead+sourceFormat.PacketFrames>Capacity)throw new InvalidOperationException("Physical audio ring cannot cover configured timeline and FIR history.");
                arrival.Reset();sourceClock.Reset();currentBurstFrames=0;
                targetFrames = sourceFormat.SampleRate / 250;
                if (initialized) { FormatChanges++; Resyncs++; } else Initializations++;
                Reset(indexStart);
            }
            timeline = packet.TimelineId;
            if (lastPacket != 0 && !changed)
            {
                double gapMs = clock.GetElapsedTime(lastPacket, now).TotalMilliseconds;
                MaximumArrivalGapMs = Math.Max(MaximumArrivalGapMs, gapMs);
                currentBurstFrames = gapMs > .25 ? packet.Frames : currentBurstFrames + packet.Frames;
            }
            else currentBurstFrames = packet.Frames;
            MaximumArrivalBurstFrames = Math.Max(MaximumArrivalBurstFrames, currentBurstFrames);
            arrival.Observe(indexStart,packet.Frames,now,clock,sourceFormat.SampleRate);
            sourceClock.Observe(indexStart,now,clock,sourceFormat.SampleRate);
            if (firstPacketTimestamp == 0) firstPacketTimestamp = now;
            if (!initialized) { Reset(indexStart); Initializations++; }
            // Arrival timing alone cannot invalidate a known sample-index timeline.
            // Delayed/reordered bursts may still fit the configured buffer and repair it.
            else if (!changed && (packet.Flags & 1) != 0)
            { Reset(indexStart); Resyncs++; }
            lastPacket = now;
            ulong end = indexStart + packet.Frames, cursor = origin + (ulong)position;
            if(end>maxEnd){
                if(lastFrontierAt!=0)frontierGapMs=Math.Max(frontierGapMs,clock.GetElapsedTime(lastFrontierAt,now).TotalMilliseconds);
                lastFrontierAt=now;
            }
            if (end <= cursor) { Late++;LateSourceFrames+=packet.Frames; return; }
            if (packet.Frames > MaximumFrames) { Overflows++; return; }
            // A stale burst or an index jump must never enlarge the limit.
            // On overflow retain the newest samples, fade and count the loss.
            if (end - cursor > (ulong)MaximumFrames)
            {
                if (!overflowSinceLastRead) { Overflows++; Resyncs++; }
                overflowSinceLastRead = true;
                if (indexStart > maxEnd && indexStart - maxEnd > (ulong)MaximumFrames) Reset(indexStart);
                else
                {
                    ulong nextOrigin = end - (ulong)MaximumFrames;
                    OverflowDroppedFrames += (long)(nextOrigin - cursor); origin = segmentStart = nextOrigin;
                    position = 0; maxEnd = Math.Max(maxEnd, origin); playing = false;
                    BeginTransition(); drift.Reset(); clockAssist.Reset(); ppm = 0;
                }
            }
            cursor = origin + (ulong)position;
            bool partiallyLate=false;
            for (int frame = 0; frame < packet.Frames; frame++)
            {
                ulong index = indexStart + (ulong)frame;
                if (index < cursor) { LateSourceFrames++;partiallyLate=true; continue; }
                int slot = (int)(index & ringMask), offset = frame * sourceFormat.BytesPerFrame;
                float left = PcmCodec.ReadFloat(packet.Pcm.AsSpan(offset), sourceFormat.Bits);
                float right = PcmCodec.ReadFloat(packet.Pcm.AsSpan(offset + sourceFormat.BytesPerSample), sourceFormat.Bits);
                if(spliced && index>=ringAnchor && index-ringAnchor<(ulong)spliceFade){
                    float mix=(index-ringAnchor+1)/(float)spliceFade;
                    left=spliceLeft+(left-spliceLeft)*mix;right=spliceRight+(right-spliceRight)*mix;
                }
                if (Has(index) && !concealed[slot])
                {
                    if (samples[slot * 2] != left || samples[slot * 2 + 1] != right) ConflictingOverlapFrames++;
                    else Duplicates++;
                    continue;
                }
                if(Has(index)&&concealed[slot])RepairedBeforePlaybackFrames++;
                tags[slot] = index; valid[slot] = true; concealed[slot] = false;
                samples[slot * 2] = left; samples[slot * 2 + 1] = right;LevelMeter.ObserveStereoFrame(left,right);
            }
            maxEnd = Math.Max(maxEnd, end);
            if(partiallyLate)Late++;
            addTiming.Record(System.Diagnostics.Stopwatch.GetTimestamp()-addStarted);
        }
    }

    void Reset(ulong start)
    {
        lastFrontierAt=0;frontierGapMs=0;peakDepletionMs=null;reserveSlewPpm=0;rebufferFloor=0;
        if(automaticCap is int goal)MaximumBufferMs=goal;
        movingReserve=false;
        LevelMeter.Reset(++meterGeneration,sourceFormat.SampleRate,sourceFormat.Bits);
        Array.Clear(valid); Array.Clear(concealed); origin = maxEnd = segmentStart = start; position = 0;
        initialized = true; playing = false; ppm = 0;driftReferenceFrames=0; drift.Reset(); clockAssist.Reset(); BeginTransition();
    }
    void BeginTransition()
    { tailLeft = lastLeft; tailRight = lastRight; tailRemaining = FadeFrames; fadeInRemaining = FadeFrames; }
    bool Has(ulong index) => valid[(int)(index & ringMask)] && tags[(int)(index & ringMask)] == index;
    double Source(ulong index, int channel) => Has(index) ? samples[(int)(index & ringMask) * 2 + channel] : 0;

    // Conceal at playback deadline, not packet arrival, so timely reordering can repair holes.
    // Prefer matching real stereo history. Fall back to interpolation or a short fade.
    void ConcealWindow(ulong start, ulong end)
    {
        ulong at = Math.Max(start, segmentStart);
        int searchBudget=2;
        while (at < maxEnd && at <= end)
        {
            if (Has(at)) { ++at; continue; }
            ulong first = at;
            while (at < maxEnd && !Has(at)) ++at;
            int length = checked((int)(at - first));
            bool before = first > 0 && Has(first - 1), after = at < maxEnd && Has(at);
            double left0 = before ? Source(first - 1, 0) : 0, right0 = before ? Source(first - 1, 1) : 0;
            double left1 = after ? Source(at, 0) : 0, right1 = after ? Source(at, 1) : 0;
            int ramp = Math.Max(1, sourceFormat.SampleRate / 1000);
            int lag=0;
            if(before && after && length>=ramp/2 && length<=6*ramp && searchBudget>0){
                searchBudget--;
                lag=MatchHistory(first,at,length);
            }
            if(lag>0)WaveformConcealedFrames+=length;
            for (int n = 0; n < length; n++)
            {
                double left, right;
                if(lag>0)
                {
                    ulong copy=first-(uint)lag+(uint)n;
                    double a=Math.Max(0,1-(n+1d)*4/ramp), b=Math.Max(0,1-(length-n)*4d/ramp);
                    left=MatchedSample(copy,0,first,at,lag,left0,left1,a,b);
                    right=MatchedSample(copy,1,first,at,lag,right0,right1,a,b);
                }
                else if (before && after && length <= sourceFormat.SampleRate / 500)
                { double t = (n + 1d) / (length + 1); left = left0 + (left1 - left0) * t; right = right0 + (right1 - right0) * t; }
                else
                {
                    double fadeOut = Math.Max(0, 1 - (n + 1d) / ramp), fadeIn = Math.Max(0, 1 - (length - n) / (double)ramp);
                    left = left0 * fadeOut + left1 * fadeIn; right = right0 * fadeOut + right1 * fadeIn;
                }
                ulong index = first + (ulong)n; int slot = (int)(index & ringMask);
                valid[slot] = concealed[slot] = true; tags[slot] = index;
                samples[slot * 2] = (float)left; samples[slot * 2 + 1] = (float)right;
            }
            ConcealedSourceFrames += length;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return ReadCore(buffer, offset, count); }
        finally
        {
            long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - started, observed;
            if(RenderedFrames>OutputSampleRate)readTiming.Record(elapsed);
            do { observed = Interlocked.Read(ref maximumReadTicks); if (elapsed <= observed) break; }
            while (Interlocked.CompareExchange(ref maximumReadTicks, elapsed, observed) != observed);
            if (count > 0 && elapsed / (double)System.Diagnostics.Stopwatch.Frequency > count / (2d * OutputSampleRate)) Interlocked.Increment(ref readDeadlineMisses);
        }
    }
    int ReadCore(float[] buffer, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset > buffer.Length - count || (count & 1) != 0) throw new ArgumentOutOfRangeException(nameof(count));
        long waiting=System.Diagnostics.Stopwatch.GetTimestamp();
        lock (gate)
        {
            readWait.Record(System.Diagnostics.Stopwatch.GetTimestamp()-waiting);
            Array.Clear(buffer, offset, count); OutputCallbacks++; CurrentReadFrames = count / 2;
            OutputFramesRequested += CurrentReadFrames; LargestReadFrames = Math.Max(LargestReadFrames, CurrentReadFrames);
            int demand = (int)Math.Ceiling(CurrentReadFrames * NominalStep);
            if(initialized)FollowAutomaticReserve(maxEnd-origin-position,demand);
            OutputDemandTooLarge = demand + filter.LookAhead > MaximumFrames;
            if (OutputDemandTooLarge) { OversizedReadCallbacks++; clockAssist.Invalidate("output_demand_too_large"); if (playing) { playing = false; BeginTransition(); } Silence(buffer, offset); return count; }
            double schedulingFrames = Math.Max(arrival.JitterMs,arrival.BurstMs)*FramesPerMs;
            int requiredPrefill = Math.Max((int)Math.Ceiling(ConservativePrefillMs * FramesPerMs),
                Math.Max((int)(4 * FramesPerMs), Math.Max(demand + (int)(2 * FramesPerMs),
                demand + (int)Math.Ceiling(schedulingFrames) + filter.LookAhead + (int)FramesPerMs)));
            RequiredPrefillMs = requiredPrefill / FramesPerMs;
            RecommendedBufferMs = Math.Ceiling((requiredPrefill + Math.Min(demand, schedulingFrames) + FramesPerMs) / FramesPerMs);
            // Every capacity needs room for the next delivery batch when
            // starting/rebuffering. A long pause can otherwise leave even
            // an 80 ms stream repeatedly restarting at its hard limit.
            int minimum=demand+filter.LookAhead+(int)Math.Ceiling(FramesPerMs);
            int reserve=(int)Math.Ceiling(Math.Max(FramesPerMs,Math.Min(demand,schedulingFrames)));
            int prefillCeiling=Math.Clamp(MaximumFrames-reserve,Math.Min(minimum,MaximumFrames),MaximumFrames);
            // Auto mode has already budgeted recent jitter. The lifetime
            // arrival/burst estimate is diagnostic and must not re-add it.
            targetFrames = Math.Min(prefillCeiling, automaticCap is int goal
                ? Math.Max(minimum,(int)Math.Ceiling(ConservativePrefill(goal)*FramesPerMs))
                : requiredPrefill);
            if (OutputCallbacks == 1 && CurrentReadFrames > OutputSampleRate / 100) { Silence(buffer, offset); return count; }
            // Packet age is diagnostic, not a playback deadline. An explicit
            // 80 ms buffer must remain usable during a 50-60 ms delivery gap.
            // The source frontier check below includes the real ASRC demand
            // and FIR lookahead and decides when fading/rebuffering is needed.
            if (!initialized) { Silence(buffer, offset); return count; }
            double level = (maxEnd - origin) - position;
            if (!playing)
            {
                if (automaticCap.HasValue && rebufferFloor > targetFrames)
                    targetFrames = Math.Min(rebufferFloor, prefillCeiling);
                if (level < targetFrames) { BufferingCallbacks++; Silence(buffer, offset); return count; }
                // Conservative capacities retain up to one actual callback of
                // extra arrived PCM. Trimming a 25ms refill to 22.5ms discarded
                // useful first-gap coverage at a 40ms cap, but keeping all old
                // backlog at a larger cap would add persistent startup latency.
                // Both policies retain the existing reserve/cap ceiling.
                int extraStartupFrames=automaticCap.HasValue||MaximumBufferMs>=40?Math.Max(sourceFormat.PacketFrames,demand):sourceFormat.PacketFrames;
                int startupCeiling=Math.Min(prefillCeiling,targetFrames+extraStartupFrames);
                if(level>startupCeiling)
                {
                    // Select a fresh starting point only while not playing.
                    // This is explicit startup/rebuffer trimming, never PLC
                    // or an unreported discard from an active timeline.
                    long trim=(long)Math.Floor(level-startupCeiling);
                    position+=trim;level-=trim;PrefillTrimmedSourceFrames+=trim;
                }
                playing = true; rebufferFloor=0; fadeInRemaining = FadeFrames;driftReferenceFrames=level;
                if(automaticCap.HasValue)movingReserve=true;
            }
            if(automaticCap.HasValue)
                peakDepletionMs=Math.Max(peakDepletionMs??0,(driftReferenceFrames-level)/FramesPerMs);
            // A changing prefill recommendation is not a new oscillator error. Apply it at the next real rebuffer.
            double sincePacket=lastPacket==0?double.PositiveInfinity:clock.GetElapsedTime(lastPacket,clock.GetTimestamp()).TotalMilliseconds;
            // Batches may arrive at a fixed phase several ms before WASAPI reads.
            // A new source frontier in this callback period is a fresh level
            // observation too. After an entire callback without new data,
            // hold the previous rate through a delivery pause.
            bool advancedThisPeriod = maxEnd != lastDriftFrontier && sincePacket <= CurrentReadFrames * 1000d / OutputSampleRate;
            lastDriftFrontier = maxEnd;
            if(sincePacket<3 || advancedThisPeriod)ppm = clockAssist.Update(level - driftReferenceFrames, CurrentReadFrames, sourceFormat.SampleRate, OutputSampleRate,
                !overflowSinceLastRead);
            double step = NominalStep * (1 + (ppm+reserveSlewPpm) / 1_000_000);
            int required=(int)Math.Ceiling(CurrentReadFrames*step)+filter.LookAhead;
            int expansion=0;
            ulong commitStart=origin+(ulong)position;
            if(level<required && automaticCap.HasValue && !wirelessReserve && fadeInRemaining==0 && tailRemaining==0){
                expansion=FindExpansion((int)Math.Ceiling(required-level),demand);
                if(expansion>0){
                    // The overlap is shorter than this read. The cursor
                    // published to Add still advances, without skipping PCM.
                    position-=expansion;
                    level+=expansion;
                    driftReferenceFrames+=expansion;
                    movingReserve=true;
                    lastExpansionAt=RenderedFrames;
                    ShortageExpansions++;
                    ExpandedSourceFrames+=expansion;
                    clockAssist.Invalidate("shortage_expansion");
                }
            }
            if (level < required)
            {
                clockAssist.Invalidate("rebuffer");
                // A second burst may be due before the one-second policy
                // poll. Re-prime with one callback of extra coverage once,
                // within the same cap and leaving space for the next burst.
                if (wirelessReserve)
                    rebufferFloor = Math.Min(targetFrames + demand, MaximumFrames - 2*demand);
                else if(automaticCap.HasValue)
                    rebufferFloor = Math.Min(targetFrames + demand, MaximumFrames - Math.Max(reserve,demand/2));
                playing = false; RebufferCount++; OutputUnderruns++; RecordUnderrun("insufficient_frontier", level);
                BeginTransition(); Silence(buffer, offset); return count;
            }
            if (firstPlaybackTimestamp == 0) firstPlaybackTimestamp = clock.GetTimestamp();
            ulong firstIndex = origin + (ulong)position;
            ulong lastIndex = origin + (ulong)(position + CurrentReadFrames * step) + (uint)filter.LookAhead;
            long concealedBefore = ConcealedSourceFrames;
            ConcealWindow(firstIndex >= (ulong)filter.History ? firstIndex - (uint)filter.History : 0, lastIndex);
            if (ConcealedSourceFrames != concealedBefore) clockAssist.Invalidate("source_gap_concealed");
            int workFrames=checked((int)(lastIndex-firstIndex)+filter.History+1);
            if(workFrames>Capacity)throw new InvalidOperationException("ASRC work window exceeds physical storage.");
            workIncomplete[0]=0;
            // Validate/copy each source sample once, not once per output-frame FIR tap. The gate preserves ownership.
            for(int n=0;n<workFrames;n++)
            {
                int relative=n-filter.History;
                ulong si=relative<0&&firstIndex<(ulong)-relative?segmentStart:relative<0?firstIndex-(ulong)-relative:firstIndex+(ulong)relative;
                if(si<segmentStart&&!Has(si))si=segmentStart;
                int slot=(int)(si& ringMask);bool exists=Has(si);
                workLeft[n]=exists?samples[slot*2]:0;workRight[n]=exists?samples[slot*2+1]:0;
                workIncomplete[n+1]=workIncomplete[n]+(!exists||concealed[slot]?1:0);
            }
            float targetGain = Mute ? 0 : Math.Clamp(float.IsFinite(Gain) ? Gain : 0, 0, 1);
            int overlapFrames=expansion==0?0:Math.Min(OutputSampleRate/500,CurrentReadFrames/4);
            for (int frame = 0; frame < CurrentReadFrames; frame++)
            {
                ulong index = origin + (ulong)position; double fraction = position - Math.Floor(position);
                gainCurrent += Math.Clamp(targetGain - gainCurrent, -1d / (OutputSampleRate * .005), 1d / (OutputSampleRate * .005));
                int workAt=checked((int)(index-firstIndex));
                filter.Convolve(workLeft.AsSpan(workAt,filter.Taps),workRight.AsSpan(workAt,filter.Taps),fraction,out double left,out double right);
                if(frame<overlapFrames){
                    filter.Convolve(workLeft.AsSpan(workAt+expansion,filter.Taps),workRight.AsSpan(workAt+expansion,filter.Taps),
                        fraction,out double originalLeft,out double originalRight);
                    double mix=(frame+1d)/overlapFrames;
                    mix=mix*mix*(3-2*mix);
                    left=originalLeft+(left-originalLeft)*mix;
                    right=originalRight+(right-originalRight)*mix;
                }
                bool incomplete=workIncomplete[workAt+filter.Taps]!=workIncomplete[workAt];
                if (incomplete) InterpolationIncompleteFrames++;
                if (concealed[(int)(index & ringMask)]) { MissingFrames++; ConcealedOutputFrames++; }
                double fade = fadeInRemaining > 0 ? 1 - --fadeInRemaining / (double)FadeFrames : 1;
                left *= gainCurrent * fade; right *= gainCurrent * fade;
                if (tailRemaining > 0) { double tail = --tailRemaining / (double)FadeFrames; left += tailLeft * tail; right += tailRight * tail; BoundaryFadeFrames++; }
                Emit(buffer, offset + frame * 2, left, right); position += step;
            }
            ulong committedEnd=origin+(ulong)position;
            for(ulong si=commitStart;si<committedEnd;si++){CommittedSourceFrames++;if(!Has(si)||concealed[(int)(si& ringMask)])PermanentGapSourceFrames++;}
            // Moving the waterline is intentional. Keep it out of the oscillator
            // feedback error so the drift controller does not undo the slew.
            driftReferenceFrames-=NominalStep*CurrentReadFrames*reserveSlewPpm/1_000_000;
            RenderedFrames += CurrentReadFrames; overflowSinceLastRead = false; return count;
        }
    }
    void Silence(float[] buffer, int offset)
    {
        for (int frame = 0; frame < CurrentReadFrames; frame++)
        {
            double left = 0, right = 0;
            if (tailRemaining > 0) { double tail = --tailRemaining / (double)FadeFrames; left = tailLeft * tail; right = tailRight * tail; BoundaryFadeFrames++; }
            Emit(buffer, offset + frame * 2, left, right);
        }
        OutputSilenceFrames += CurrentReadFrames;
    }
    void Emit(float[] buffer, int offset, double left, double right)
    {
        left = Math.Clamp(left, -1, 1); right = Math.Clamp(right, -1, 1);
        double dl = left - lastLeft, dr = right - lastRight, step = Math.Max(Math.Abs(dl), Math.Abs(dr));
        MaximumOutputStep = Math.Max(MaximumOutputStep, step);
        MaximumOutputSecondDifference = Math.Max(MaximumOutputSecondDifference, Math.Max(Math.Abs(dl - previousDeltaLeft), Math.Abs(dr - previousDeltaRight)));
        if (step > .25) OutputStepsOverQuarterScale++;
        buffer[offset] = (float)left; buffer[offset + 1] = (float)right;
        lastLeft = left; lastRight = right; previousDeltaLeft = dl; previousDeltaRight = dr;
    }
    void RecordUnderrun(string reason, double level)
    {
        long now = clock.GetTimestamp();
        double sincePlayback = firstPlaybackTimestamp == 0 ? 0 : clock.GetElapsedTime(firstPlaybackTimestamp, now).TotalMilliseconds;
        if (sincePlayback < 1000) StartupUnderruns++; else SteadyUnderruns++;
        if (underrunEvents.Count < 16) underrunEvents.Add(new(reason,
            firstPacketTimestamp == 0 ? 0 : clock.GetElapsedTime(firstPacketTimestamp, now).TotalMilliseconds,
            sincePlayback, level / FramesPerMs, CurrentReadFrames * 1000d / OutputSampleRate,
            targetFrames / FramesPerMs, lastPacket == 0 ? 0 : clock.GetElapsedTime(lastPacket, now).TotalMilliseconds));
    }
}

public sealed record AudioUnderrunEvent(string Reason, double SinceFirstPacketMs,
    double SinceFirstPlaybackMs, double BufferMs, double DemandMs, double TargetMs, double LastPacketAgeMs);
