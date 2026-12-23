using System.Diagnostics;

namespace UsbAudioBridge;

/// <summary>XOR-4 packet recovery. Original packets are released immediately; no second jitter buffer.</summary>
public sealed class AudioFec
{
    const int Capacity = 32, MaxPacket = 816, ParitySlot = 4, Header = 40;
    sealed class Group
    {
        // The UDP receive buffer is reused immediately. Keep only the wire
        // bytes needed for repair, with room for the larger final parity slot.
        readonly byte[] storage = new byte[5 * MaxPacket + Header];
        readonly int[] lengths = new int[5];
        public (uint Epoch, uint Base) Key;
        public long Last;
        public ReadOnlySpan<byte> this[int slot] => storage.AsSpan(slot * MaxPacket, lengths[slot]);
        public void Reset((uint Epoch, uint Base) key) { Key = key; Array.Clear(lengths); }
        public void Store(int slot, ReadOnlySpan<byte> bytes)
        {
            bytes.CopyTo(storage.AsSpan(slot * MaxPacket));
            lengths[slot] = bytes.Length;
        }
    }

    // Keep the least recently updated group first. Only expired groups
    // need to be examined, even with out-of-order packets and late parity.
    readonly Dictionary<(uint Epoch,uint Base),LinkedListNode<Group>> groups = new();
    readonly LinkedList<Group> active = new();
    readonly Stack<LinkedListNode<Group>> free = new(Capacity);
    uint boundStream;ulong boundToken;
    public long Repairs{get;private set;}public long ParityPackets{get;private set;}public long ExpiredGroups{get;private set;}
    public void Clear()
    {
        while (active.First is {} node) Recycle(node);
    }
    void Recycle(LinkedListNode<Group> node)
    {
        active.Remove(node);
        groups.Remove(node.Value.Key);
        free.Push(node);
    }
    Group Touch((uint Epoch, uint Base) key)
    {
        long now = Stopwatch.GetTimestamp();
        while (active.First is {} oldest && Stopwatch.GetElapsedTime(oldest.Value.Last, now).TotalMilliseconds > 100)
        {
            Recycle(oldest);
            ExpiredGroups++;
        }
        if (groups.TryGetValue(key, out var node))
        {
            if (node == active.Last) { node.Value.Last = now; return node.Value; }
            active.Remove(node);
        }
        else
        {
            if (active.Count == Capacity) { Recycle(active.First!); ExpiredGroups++; }
            node = free.Count > 0 ? free.Pop() : new LinkedListNode<Group>(new Group());
            node.Value.Reset(key);
            groups.Add(key, node);
        }
        node.Value.Last = now;
        active.AddLast(node);
        return node.Value;
    }
    public static bool IsParity(ReadOnlySpan<byte> p)=>p.Length>=4&&p[..4].SequenceEqual("UABF"u8);
    public byte[]? Observe(byte[] raw,StreamDescriptor descriptor)=>ObserveCore(raw,descriptor,false,out _);
    internal AudioPacket? ObserveValidated(ReadOnlySpan<byte> raw,StreamDescriptor descriptor)
    {
        ObserveCore(raw,descriptor,true,out var decoded);
        return decoded;
    }
    byte[]? ObserveCore(ReadOnlySpan<byte> raw,StreamDescriptor descriptor,bool validated,out AudioPacket? decoded)
    {
        decoded = null;
        if(boundStream!=descriptor.StreamId||boundToken!=descriptor.Token){Clear();boundStream=descriptor.StreamId;boundToken=descriptor.Token;}
        bool parity=IsParity(raw);uint epoch,first;
        if(parity)
        {
            if(raw.Length<88||raw.Length>MaxPacket+Header||raw[4]!=1||raw[5]!=4||Wire.Read16(raw,6)!=Header||Wire.Read32(raw,8)!=descriptor.StreamId||Wire.Read64(raw,20)!=descriptor.Token||Wire.Read16(raw,38)!=0||Wire.Read16(raw,36)!=raw.Length-Header)
                throw new InvalidDataException("Malformed FEC packet");
            epoch=Wire.Read32(raw,12);first=Wire.Read32(raw,16);
            if((first&3)!=0||(epoch!=descriptor.Epoch&&(!descriptor.FollowUsb||unchecked((int)(epoch-descriptor.Epoch))<=0)))throw new InvalidDataException("Stale FEC group");
            for(int i=0;i<4;i++)if(Wire.Read16(raw,28+2*i)<48||Wire.Read16(raw,28+2*i)>raw.Length-40)throw new InvalidDataException("Invalid FEC source length");
            ParityPackets++;
        }
        else
        {
            if(raw.Length>MaxPacket)throw new InvalidDataException("Oversized FEC source packet");
            if(!validated)_=AudioCodec.Parse(raw,descriptor,deferSbc:true);epoch=Wire.Read32(raw,12);first=Wire.Read32(raw,16)&~3u;
            if(Wire.Read16(raw,6)!=0)return null;
        }
        var group = Touch((epoch,first));
        group.Store(parity ? ParitySlot : (int)(Wire.Read32(raw,16)&3), raw);
        var check = group[ParitySlot];
        if(check.IsEmpty)return null;
        int missing=-1;for(int i=0;i<4;i++)if(group[i].IsEmpty){if(missing>=0)return null;missing=i;}
        if(missing<0)return null;
        byte[] repair = check.Slice(Header, Wire.Read16(check,28+missing*2)).ToArray();
        for(int i=0;i<4;i++)
        {
            if(i==missing)continue;
            var data=group[i];
            if(data.Length!=Wire.Read16(check,28+i*2))throw new InvalidDataException("FEC length disagrees with source packet");
            int length=Math.Min(data.Length,repair.Length);
            for(int n=0;n<length;n++)repair[n]^=data[n];
        }
        decoded=AudioCodec.Parse(repair.AsSpan(),descriptor,deferSbc:true);
        if(decoded.Flags!=0||decoded.Sequence!=unchecked(first+(uint)missing)||Wire.Read32(repair,12)!=epoch)
            throw new InvalidDataException("Invalid reconstructed FEC identity");
        group.Store(missing,repair);Repairs++;return repair;
    }
    public static byte[] Encode(IReadOnlyList<byte[]> packets)
    {
        if(packets.Count!=4)throw new ArgumentException("Four contiguous UABA packets required");int max=packets.Max(p=>p.Length);if(max>816)throw new ArgumentException("Oversized UABA packet");
        byte[] result=new byte[40+max];"UABF"u8.CopyTo(result);result[4]=1;result[5]=4;Wire.Write16(result,6,40);packets[0].AsSpan(8,8).CopyTo(result.AsSpan(8));
        uint first=Wire.Read32(packets[0],16);if((first&3)!=0)throw new ArgumentException("FEC group is not aligned");Wire.Write32(result,16,first);packets[0].AsSpan(40,8).CopyTo(result.AsSpan(20));Wire.Write16(result,36,(ushort)max);
        for(int i=0;i<4;i++){byte[] p=packets[i];if(Wire.Read32(p,16)!=unchecked(first+(uint)i)||!p.AsSpan(8,8).SequenceEqual(packets[0].AsSpan(8,8))||!p.AsSpan(40,8).SequenceEqual(packets[0].AsSpan(40,8)))throw new ArgumentException("Mixed FEC group");Wire.Write16(result,28+2*i,(ushort)p.Length);for(int n=0;n<p.Length;n++)result[40+n]^=p[n];}
        return result;
    }
}
