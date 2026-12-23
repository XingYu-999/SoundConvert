using System.Diagnostics;

namespace UsbAudioBridge;

// Synthesis carries history across frames. Give reordered/FEC packets one XOR group to arrive.
// In-order traffic is decoded immediately. A real gap resets synthesis at the next sample index.
internal sealed class SbcReceiveQueue(Action<AudioPacket> publish,bool ordered=false)
{
    readonly SbcDecoder decoder = new();
    readonly List<AudioPacket> waiting = new(5);
    ulong? timeline, nextSample;
    uint nextSequence;
    int pool;
    long waitingSince;
    public bool Pending => waiting.Count != 0;
    public int RemainingMicroseconds => (int)Math.Clamp(12000 - Stopwatch.GetElapsedTime(waitingSince).TotalMicroseconds,0,12000);

    public void DiscardIfNewStream(StreamDescriptor stream)
    {
        if (timeline == (stream.FollowUsb ? unchecked(stream.Token + stream.Epoch) : stream.Token)) return;
        waiting.Clear();
        timeline = null;
        nextSample = null;
    }

    public void Push(AudioPacket packet, int bitpool)
    {
        if (timeline != packet.TimelineId)
        {
            waiting.Clear();
            nextSample = null;
            // A first packet from the opening XOR group may precede repair of sequence zero.
            nextSequence = packet.Sequence < 4 ? 0 : packet.Sequence;
            timeline = packet.TimelineId;
            pool = bitpool;
        }
        int distance = unchecked((int)(packet.Sequence - nextSequence));
        if (distance < 0) return;
        // RFCOMM already provides ordered delivery. A skipped frame expired
        // at the board and cannot arrive after its successor.
        if (ordered || distance == 0) Emit(packet);
        else
        {
            if (waiting.Any(p => p.Sequence == packet.Sequence)) return;
            if (!Pending) waitingSince = Stopwatch.GetTimestamp();
            waiting.Add(packet);
        }
        Drain(false);
    }

    public void FlushExpired() { if (Pending && RemainingMicroseconds == 0) Drain(true); }

    void Drain(bool expired)
    {
        while (Pending)
        {
            int nearest = 0, furthest = 0;
            for (int i = 0; i < waiting.Count; i++)
            {
                if (unchecked((int)(waiting[i].Sequence-waiting[nearest].Sequence)) < 0) nearest=i;
                furthest=Math.Max(furthest,unchecked((int)(waiting[i].Sequence-nextSequence)));
            }
            var first=waiting[nearest];
            if (first.Sequence != nextSequence && !expired && furthest < 4 && RemainingMicroseconds > 0) break;
            waiting.RemoveAt(nearest);
            Emit(first);
        }
    }

    void Emit(AudioPacket packet)
    {
        if (nextSample != packet.SampleIndex) decoder.Reset();
        byte[] pcm = decoder.Decode(packet.SbcFrame!,packet.Format,pool);
        nextSequence = unchecked(packet.Sequence + 1);
        nextSample = packet.SampleIndex + packet.Frames;
        publish(packet with { Pcm=pcm, SbcFrame=null });
    }
}
