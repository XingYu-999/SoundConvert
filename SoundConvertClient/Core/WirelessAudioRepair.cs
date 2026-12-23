using System.Diagnostics;

namespace UsbAudioBridge;

internal delegate void DeliverWirelessBundle(ReadOnlySpan<byte> bundle);

// Only the receive thread accesses this queue. In-order audio takes the
// allocation-free path. A gap temporarily holds subsequent datagrams so a
// repaired SBC frame passes through the synthesis filter in sample order.
internal sealed class WirelessAudioRepair(DeliverWirelessBundle deliver, Action<byte[]> request, int bufferMs,bool indexedPlayback=false)
{
    sealed record Pending(uint First, uint Last, long Arrived, byte[]? Wire);
    readonly List<Pending> waiting = new();
    readonly record struct Hole(uint First,int Count,long At);
    readonly List<Hole> holes = new();
    readonly byte[] nack = new byte[28];
    volatile int waitMs = Math.Clamp(bufferMs - 40, 10, 180);
    volatile int limitMs=bufferMs;
    ulong? token;
    uint streamId, epoch, next;
    long lastRequest;
    public void SetBufferMs(int ms){limitMs=ms;waitMs=Math.Clamp(ms-40,10,180);}
    public long LateRepairsDelivered {get;private set;}
    public bool Waiting => waiting.Count > 0;
    public long Requests { get; private set; }
    public long Expirations { get; private set; }
    public long FilledGaps { get; private set; }

    public void Push(ReadOnlySpan<byte> wire, StreamDescriptor stream)
    {
        Span<int> sizes = stackalloc int[4];
        int count = AudioCodec.SplitBundle(wire, sizes);
        var firstPacket = wire[6..];
        uint first = Wire.Read32(firstPacket,16), last = first, incomingEpoch = Wire.Read32(firstPacket,12);
        for (int i = 0, at = 6; i < count; at += sizes[i++])
        {
            var packet = wire[at..];
            uint sequence = Wire.Read32(packet,16);
            if (Wire.Read32(packet,8) != stream.StreamId || Wire.Read64(packet,40) != stream.Token ||
                Wire.Read32(packet,12) != incomingEpoch || (i > 0 && unchecked((int)(sequence-last)) <= 0))
                throw new InvalidDataException("Inconsistent wireless audio bundle");
            last = sequence;
        }
        if (incomingEpoch != stream.Epoch && (!stream.FollowUsb || unchecked((int)(incomingEpoch-stream.Epoch)) < 0))
            throw new InvalidDataException("Stale wireless audio timeline");
        if (token != stream.Token || epoch != incomingEpoch || streamId != stream.StreamId)
        {
            waiting.Clear();holes.Clear();
            token = stream.Token; streamId = stream.StreamId; epoch = incomingEpoch;
            next = first; lastRequest = 0;
        }
        int distance = unchecked((int)(first-next));
        if (distance < 0){
            if(indexedPlayback && stream.Codec!=AudioTransportCodec.Sbc && TakeHole(first,last)){
                deliver(wire);LateRepairsDelivered++;
            }
            return;
        }
        if (distance == 0)
        {
            if (Waiting) FilledGaps++;
            deliver(wire);
            next = unchecked(last+1);
            lastRequest = 0;
        }
        else
        {
            int i = 0;
            while (i < waiting.Count && unchecked((int)(first-waiting[i].First)) > 0) i++;
            if (i < waiting.Count && waiting[i].First == first) return;
            // The output ring accepts PCM by sample index. PCM and packet-local
            // IMA can fill later slots immediately while the NACK is pending.
            // SBC synthesis and ordered subscribers still receive in sequence.
            bool playAhead=indexedPlayback && stream.Codec!=AudioTransportCodec.Sbc;
            if(playAhead)deliver(wire);
            waiting.Insert(i, new(first,last,Stopwatch.GetTimestamp(),playAhead?null:wire.ToArray()));
        }
        Service(stream);
    }

    public void Service(StreamDescriptor stream)
    {
        if (stream.Token != token || stream.StreamId != streamId) { waiting.Clear(); return; }
        // Unlike PCM, SBC cannot release newer frames into the output ring
        // while waiting for repair. Leave time for synthesis and the next
        // render callback, even on a stream whose cap just grew.
        int deadlineMs = stream.Codec == AudioTransportCodec.Sbc
            ? Math.Min(waitMs, Math.Clamp((limitMs-32)/2,10,40)) : waitMs;
        while (Waiting)
        {
            var head = waiting[0];
            int missing = unchecked((int)(head.First-next));
            if (missing > 0 && waiting.Count < 64 && Stopwatch.GetElapsedTime(head.Arrived).TotalMilliseconds < deadlineMs)
            {
                if (lastRequest == 0 || Stopwatch.GetElapsedTime(lastRequest).TotalMilliseconds >= 18)
                {
                    "UABR"u8.CopyTo(nack); nack[4] = 1; nack[5] = (byte)Math.Min(missing,64);
                    Wire.Write32(nack,8,streamId); Wire.Write32(nack,12,epoch);
                    Wire.Write32(nack,16,next); Wire.Write64(nack,20,stream.Token);
                    request(nack); Requests++; lastRequest = Stopwatch.GetTimestamp();
                }
                return;
            }
            waiting.RemoveAt(0);
            if (missing < 0) continue;
            if (missing > 0){
                Expirations++;
                if(indexedPlayback && stream.Codec!=AudioTransportCodec.Sbc)
                    RememberHole(new(head.First-(uint)Math.Min(512,missing),Math.Min(512,missing),head.Arrived));
            }
            if(head.Wire is {} retained)deliver(retained);
            next = unchecked(head.Last+1);
            lastRequest = 0;
        }
    }

    void RememberHole(Hole hole){
        if(holes.Count==64)holes.RemoveAt(0);
        holes.Add(hole);
    }
    bool TakeHole(uint first,uint last){
        uint span=unchecked(last-first+1);
        if(span is 0 or >512)return false;
        for(int i=holes.Count-1;i>=0;i--){
            var hole=holes[i];
            if(Stopwatch.GetElapsedTime(hole.At).TotalMilliseconds>limitMs){holes.RemoveAt(i);continue;}
            uint offset=unchecked(first-hole.First);
            if(offset>=(uint)hole.Count || span>(uint)hole.Count-offset)continue;
            holes.RemoveAt(i);
            if(offset!=0)RememberHole(new(hole.First,(int)offset,hole.At));
            int tail=hole.Count-(int)(offset+span);
            if(tail>0)RememberHole(new(unchecked(last+1),tail,hole.At));
            return true;
        }
        return false;
    }
}
