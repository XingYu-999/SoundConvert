namespace UsbAudioBridge;

// RFCOMM is a byte stream. The original audio header already carries the
// payload length. One read can split a header or span multiple RFCOMM frames.
internal sealed class BluetoothAudioFrames
{
    readonly byte[] frame=new byte[192];
    int remaining,bytes;

    public ReadOnlySpan<byte> Read(Stream channel)
    {
        // Elided headers describe consecutive SBC frames only. Reconstruct
        // each one before applying the normal session and codec checks.
        if(remaining==0)
        {
            channel.ReadExactly(frame.AsSpan(0,48));
            bytes=Wire.Read16(frame,36);
            remaining=frame[39];
            if(!frame.AsSpan().StartsWith("UABA"u8)||frame[5]!=48||bytes>frame.Length-48||
               remaining>11||48+bytes*(remaining+1)>980||
               (remaining!=0&&(frame[4]!=2||frame[38]!=2||Wire.Read16(frame,6)!=0||
                Wire.Read16(frame,32)!=SbcDecoder.Frames||bytes==0||
                Wire.Read64(frame,20)>ulong.MaxValue-(ulong)(remaining*SbcDecoder.Frames))))
                throw new InvalidDataException("蓝牙音频帧头错误，请重新开始输出。");
            frame[39]=0;
        }
        else
        {
            remaining--;
            Wire.Write32(frame,16,unchecked(Wire.Read32(frame,16)+1));
            Wire.Write64(frame,20,Wire.Read64(frame,20)+SbcDecoder.Frames);
        }
        channel.ReadExactly(frame.AsSpan(48,bytes));
        return frame.AsSpan(0,48+bytes);
    }

    // The PC can finish Connect before BTstack delivers CHANNEL_OPENED.
    // Only a rejected PREPARE is safe to retry. Never retry a started stream.
    public static async Task<System.Text.Json.JsonElement> PrepareAsync(
        ControlSession control,string op,object args,CancellationToken ct)
    {
        for(int attempt=0;;attempt++)
        {
            try {return await control.RequestAudioAsync(op,args,ct:ct).ConfigureAwait(false);}
            catch(DeviceException error)when(error.Code=="BT_NOT_CONNECTED"&&attempt<3)
            {await Task.Delay(100<<attempt,ct).ConfigureAwait(false);}
        }
    }

    // The playback worker owns all reads on its channel. Capture has
    // exclusive access to a separate channel during negotiation.
    public static async Task ProbeAsync(Stream channel,byte[] probe,Task? playbackEcho,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(4000);
        try
        {
            await channel.WriteAsync(probe,deadline.Token).ConfigureAwait(false);
            if(playbackEcho is not null)
                await playbackEcho.WaitAsync(deadline.Token).ConfigureAwait(false);
            else
            {
                var echo=new byte[probe.Length];
                await channel.ReadExactlyAsync(echo,deadline.Token).ConfigureAwait(false);
                if(!echo.AsSpan().SequenceEqual(probe))throw new InvalidDataException("蓝牙输入通道身份校验失败。");
            }
        }
        catch(OperationCanceledException error)when(!ct.IsCancellationRequested)
        {throw new TimeoutException("蓝牙音频通道探测超时，请检查配对并重试。",error);}
    }
}
