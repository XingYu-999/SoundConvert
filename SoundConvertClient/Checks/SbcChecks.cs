using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace UsbAudioBridge.Checks;

static class SbcChecks
{
    sealed record Vector(byte[] Wire,byte[] Reference);
    static List<Vector> Read(Stream input)
    {
        using var reader=new BinaryReader(input);
        var result=new List<Vector>();
        while(input.Position<input.Length)
        {
            int size=reader.ReadUInt16();
            var frame=reader.ReadBytes(size);
            var pcm=reader.ReadBytes(512);
            if(frame.Length!=size || pcm.Length!=512) throw new InvalidDataException("Truncated SBC test vector");
            result.Add(new(frame,pcm));
        }
        return result;
    }

    static int Difference(byte[] pcm,byte[] reference,int width)
    {
        if(pcm.Length!=256*width) throw new Exception("Wrong PCM duration");
        int peak=0;
        for(int i=0;i<256;i++)
        {
            int actual=PcmCodec.ReadSigned(pcm.AsSpan(i*width),8*width) >> (8*(width-2));
            int expected=BinaryPrimitives.ReadInt16LittleEndian(reference.AsSpan(i*2));
            peak=Math.Max(peak,Math.Abs(actual-expected));
        }
        return peak;
    }

    static async Task CheckBluetooth(List<Vector> sample)
    {
        // Simulate the RFCOMM byte stream with independent TCP endpoints.
        // There is still a separate control connection, just like on the board.
        await using var device=new AudioThreadingChecks.LoopbackDevice { EnableSbc=true, BluetoothAudio=true, FollowUsb=true };
        await using var control=new ControlSession();
        await control.ConnectAsync("127.0.0.1",device.ControlPort);
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var client=new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var remote=await listener.AcceptTcpClientAsync();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var ct=limit.Token;
        var stream=remote.GetStream();
        await using var rx=new AudioReceiver(control,port:0,codec:AudioTransportCodec.Sbc,
            sbcBitpool:sample[0].Wire[50],bluetoothAudio:client.GetStream());
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received=new List<AudioPacket>();
        rx.Packet+=p=>{received.Add(p);if(received.Count==4)done.TrySetResult();};
        var start=rx.StartAsync(ct);
        byte[] probe=new byte[48];
        await stream.ReadExactlyAsync(probe,ct);
        if(rx.Descriptor is not {SourcePort:0,ReceivePort:0} d||!probe.SequenceEqual(AudioCodec.Probe(d)))
            throw new Exception("RFCOMM probe or endpoint negotiation");
        await stream.WriteAsync(probe.AsMemory(0,15),ct);
        await stream.WriteAsync(probe.AsMemory(15),ct);
        await start;
        var batch=sample[0].Wire.Take(48).Concat(sample.Take(4).SelectMany(v=>v.Wire.Skip(48))).ToArray();
        Wire.Write32(batch,8,d.StreamId);Wire.Write32(batch,12,d.Epoch);Wire.Write64(batch,40,d.Token);
        batch[39]=3;
        await stream.WriteAsync(batch.AsMemory(0,55),ct);
        await stream.WriteAsync(batch.AsMemory(55),ct);
        await done.Task.WaitAsync(ct);
        for(int i=0;i<4;i++)
            if(received[i].Sequence!=i||received[i].SampleIndex!=128ul*(uint)i||Difference(received[i].Pcm,sample[i].Reference,2)>12)
                throw new Exception("RFCOMM SBC batch reconstruction");
        batch[39]=255;
        await stream.WriteAsync(batch.AsMemory(0,48),ct);
        while(rx.Fault is null)await Task.Delay(10,ct);
        if(device.PrepareCount!=2||rx.Accepted!=4||!control.IsConnected)throw new Exception("Malformed RFCOMM frame affected the control path");
        Console.WriteLine("PASS: independent Bluetooth audio byte stream, split probe, batched SBC and malformed frame isolation");
    }
    public static async Task<int> RunAsync()
    {
        var sample=Read(typeof(SbcChecks).Assembly.GetManifestResourceStream("sbc-48k-reference.bin")!);
        string[] args=Environment.GetCommandLineArgs();
        int index=Array.IndexOf(args,"--sbc-vectors");
        var vectors=index<0 ? sample : Read(File.OpenRead(args[index+1]));
        var decoder=new SbcDecoder();
        int maxError=0;
        foreach(var v in vectors)
        {
            uint seq=Wire.Read32(v.Wire,16);
            if(seq==0) decoder.Reset();
            if(Wire.Read64(v.Wire,20)!=seq*128ul) throw new Exception("SBC packet sample index");
            int pool=v.Wire[50];
            var format=new AudioFormat((int)Wire.Read32(v.Wire,28),v.Wire[35]==2?24:16);
            var pcm=decoder.Decode(v.Wire.AsSpan(48),format,pool);
            int difference=Difference(pcm,v.Reference,format.BytesPerSample);
            if(difference>12) throw new Exception($"SBC reference difference {difference} at {format.Label} bitpool {pool} frame {seq}");
            maxError=Math.Max(maxError,difference);
        }
        var d=new StreamDescriptor(1,3,4,49162,49162,AudioFormat.Pcm16,128,Codec:AudioTransportCodec.Sbc);
        foreach(int field in new[]{4,32,38,48,49,50,51,52,53})
        {
            var bytes=(byte[])sample[0].Wire.Clone(); bytes[field]^=1;
            try { AudioCodec.Parse(bytes,d); throw new Exception("Accepted invalid SBC field "+field); }
            catch(InvalidDataException) { }
        }
        // Exercise an explicit non-default bitpool when the full board corpus is supplied.
        if(index>=0) sample=vectors.Where(v=>Wire.Read32(v.Wire,28)==48000 && v.Wire[35]==1 && v.Wire[50]==32).Take(4).ToList();
        await CheckBluetooth(sample);
        int negotiatedPool=sample[0].Wire[50];
        await using var device=new AudioThreadingChecks.LoopbackDevice { EnableSbc=true, FollowUsb=true };
        await using var control=new ControlSession();
        await control.ConnectAsync("127.0.0.1",device.ControlPort);
        await using var rx=new AudioReceiver(control,"127.0.0.1",0,requestFec:true,codec:AudioTransportCodec.Sbc,sbcBitpool:negotiatedPool);
        var complete=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received=new List<AudioPacket>();
        rx.Packet+=p=>{received.Add(p);if(received.Count==4)complete.TrySetResult();};
        await rx.StartAsync();
        var packets=sample.Select(v=>(byte[])v.Wire.Clone()).ToArray();
        foreach(var packet in packets)
        {
            Wire.Write32(packet,8,rx.Descriptor!.StreamId);
            Wire.Write64(packet,40,rx.Descriptor.Token);
        }
        // Packet 1 is erased, 2/3 are reversed. Repair must precede synthesis of both later frames.
        foreach(int i in new[]{0,3,2}) device.SendDatagram(packets[i]);
        device.SendDatagram(AudioFec.Encode(packets));
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(3));
        for(int i=0;i<4;i++)
            if(received[i].Sequence!=i || Difference(received[i].Pcm,sample[i].Reference,2)>12)
                throw new Exception($"SBC UDP/FEC frame {i}, received {received[i].Sequence}, peak error {Difference(received[i].Pcm,sample[i].Reference,2)}");
        device.FollowUsb=false;
        device.SwitchFormat(AudioFormat.Pcm24);
        using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            while(rx.State!="WAITING_SBC_SAMPLE_RATE") await Task.Delay(10,deadline.Token);
            device.SwitchFormat(AudioFormat.Pcm16);
            while(rx.FormatRecoveries==0) await Task.Delay(10,deadline.Token);
        }
        await using var oldBoard=new AudioThreadingChecks.LoopbackDevice();
        await using var legacyControl=new ControlSession();
        await legacyControl.ConnectAsync("127.0.0.1",oldBoard.ControlPort);
        await using var unsupported=new AudioReceiver(legacyControl,"127.0.0.1",0,codec:AudioTransportCodec.Sbc);
        try { await unsupported.StartAsync(); throw new Exception("SBC accepted without firmware confirmation"); }
        catch(NotSupportedException) { }
        Console.WriteLine($"PASS: {vectors.Count} SBC frames vs independent reference, peak difference {maxError} PCM16 units; negotiated UDP, reorder and XOR4 repair");
        return vectors.Count+19;
    }
}
