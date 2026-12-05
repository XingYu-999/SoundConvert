using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UsbAudioBridge.Provisioning;

namespace SoundConvertClient.Runtime.Provisioning;

public sealed record UsbProvisioningDevice(string Port, string Serial)
{
    public string DisplayName => $"{Port} · RP2350B-Plus-W · {Serial}";
}

/// <summary>CDC-only PID. Never probes unrelated COM ports; serial survives re-enumeration.</summary>
public sealed class UsbProvisioningTransport : IProvisioningChannel
{
    readonly FileStream stream;
    readonly SemaphoreSlim gate = new(1, 1);
    uint requestId = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
    bool disposed;
    public static IReadOnlyList<UsbProvisioningDevice> FindDevices()
    {
        List<UsbProvisioningDevice> result = [];
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (root is null) return result;
        foreach (var hardware in root.GetSubKeyNames().Where(x => x.Equals("VID_CAFE&PID_402C&MI_00", StringComparison.OrdinalIgnoreCase) || x.Equals("VID_CAFE&PID_402C", StringComparison.OrdinalIgnoreCase)))
        {
            using var hardwareKey = root.OpenSubKey(hardware);
            if (hardwareKey is null) continue;
            foreach (var serial in hardwareKey.GetSubKeyNames())
            {
                using var parameters = hardwareKey.OpenSubKey(serial + @"\Device Parameters");
                if (parameters?.GetValue("PortName") is string port && port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                {
                    string instance = @"USB\" + hardware + @"\" + serial;
                    if(CM_Locate_DevNode(out uint node,instance,0)!=0)continue;
                    string stableSerial=serial;
                    if(hardware.Contains("MI_00",StringComparison.OrdinalIgnoreCase)&&CM_Get_Parent(out uint parent,node,0)==0){var id=new StringBuilder(512);if(CM_Get_Device_ID(parent,id,512,0)==0)stableSerial=id.ToString().Split('\\')[^1];}
                    result.Add(new(port,stableSerial));
                }
            }
        }
        return result.DistinctBy(x => x.Port).OrderBy(x => x.Port).ToArray();
    }

    public UsbProvisioningTransport(string port)
    {
        if (!FindDevices().Any(x => x.Port.Equals(port, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("未找到此无线板维护端口。请接入开发板并进入 USB 配网模式。");
        var handle = CreateFile(@"\\.\" + port, 0xc0000000, 0, 0, 3, 0, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开 USB 维护端口。");
        try
        {
            var state=new Dcb { Length=(uint)Marshal.SizeOf<Dcb>() };
            if(!GetCommState(handle,ref state))throw new Win32Exception(Marshal.GetLastWin32Error());
            state.Baud=115200;state.Flags=1u|(1u<<4);state.ByteSize=8;state.Parity=state.StopBits=0;
            if(!SetCommState(handle,ref state))throw new Win32Exception(Marshal.GetLastWin32Error());
            var timeouts = new CommTimeouts { ReadIntervalTimeout = uint.MaxValue, ReadTotalTimeoutConstant = 100, WriteTotalTimeoutConstant = 1000 };
            if (!SetCommTimeouts(handle, ref timeouts) || !EscapeCommFunction(handle, 5)) throw new Win32Exception(Marshal.GetLastWin32Error()); // SETDTR
            stream = new FileStream(handle, FileAccess.ReadWrite, 1, false);
        }
        catch { handle.Dispose(); throw; }
    }

    public async Task<JsonElement> RequestAsync(object request, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        byte[] payload = [];
        byte[] frame = [];
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            payload=JsonSerializer.SerializeToUtf8Bytes(request);
            if (++requestId == 0) requestId = 1;
            frame = ProvisioningCodec.Encode(requestId, payload);
            // All serial I/O stays on one worker. Every read has a kernel timeout.
            return await Task.Run(() => Exchange(frame, requestId, timeout ?? TimeSpan.FromSeconds(3), cancellationToken), cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload); CryptographicOperations.ZeroMemory(frame); gate.Release();
        }
    }

    JsonElement Exchange(byte[] frame, uint id, TimeSpan timeout, CancellationToken ct)
    {
        var until = DateTime.UtcNow + timeout;
        stream.Write(frame); // Buffer size is 1; avoid unbounded serial FlushFileBuffers.
        byte[] receive = new byte[4116]; int used = 0;
        try
        {
            while (DateTime.UtcNow < until)
            {
                ct.ThrowIfCancellationRequested();
                int n = stream.Read(receive, used, 1); if (n == 0) continue;
                used++;
                while (used > 0 && !receive.AsSpan(0, Math.Min(used, 4)).SequenceEqual("UABP"u8[..Math.Min(used, 4)]))
                { Array.Copy(receive, 1, receive, 0, --used); }
                if (used < 16) continue;
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(receive.AsSpan(12));
                if (size > 4096 || receive[4] != 1) { used = 0; continue; }
                if (used < size + 20) continue;
                if (BinaryPrimitives.ReadUInt32LittleEndian(receive.AsSpan(8)) != id) { used = 0; continue; }
                return ProvisioningCodec.Decode(receive.AsSpan(0, used), id);
            }
            throw new TimeoutException("USB 配网响应超时；保存操作请重新连接并查询 revision。");
        }
        finally { CryptographicOperations.ZeroMemory(receive); }
    }
    public ValueTask DisposeAsync()
    {
        disposed = true; stream.Dispose(); return ValueTask.CompletedTask;
    }
    [StructLayout(LayoutKind.Sequential)] struct Dcb {public uint Length,Baud,Flags;public ushort Reserved,XonLimit,XoffLimit;public byte ByteSize,Parity,StopBits;public sbyte XonChar,XoffChar,ErrorChar,EofChar,EventChar;public ushort Reserved1;}
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] static extern uint CM_Locate_DevNode(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] static extern uint CM_Get_Device_ID(uint node,StringBuilder id,uint length,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetCommState(SafeFileHandle handle,ref Dcb state);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetCommState(SafeFileHandle handle,ref Dcb state);
    [StructLayout(LayoutKind.Sequential)] struct CommTimeouts { public uint ReadIntervalTimeout, ReadTotalTimeoutMultiplier, ReadTotalTimeoutConstant, WriteTotalTimeoutMultiplier, WriteTotalTimeoutConstant; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetCommTimeouts(SafeFileHandle handle, ref CommTimeouts timeouts);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool EscapeCommFunction(SafeFileHandle handle, uint function);
}
