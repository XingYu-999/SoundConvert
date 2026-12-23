using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using UsbAudioBridge;

namespace SoundConvertClient;

internal static class WindowsBluetooth
{
    const string Prefix="SoundConvert-";
    const int Rfcomm=3;
    [StructLayout(LayoutKind.Sequential)]
    struct RadioSearch { public uint Size; }
    [StructLayout(LayoutKind.Sequential)]
    struct DeviceSearch
    {
        public uint Size;
        public int Authenticated,Remembered,Unknown,Connected,Inquiry;
        public byte Timeout;
        public IntPtr Radio;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct DeviceInfo
    {
        public uint Size;
        public ulong Address;
        public uint Class;
        public int Connected,Remembered,Authenticated;
        // Two SYSTEMTIME values, each eight WORDs.
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=16)] public ushort[] Times;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=248)] public string Name;
    }
    [DllImport("bthprops.cpl",SetLastError=true)]
    static extern IntPtr BluetoothFindFirstRadio(ref RadioSearch search,out SafeFileHandle radio);
    [DllImport("bthprops.cpl")] static extern bool BluetoothFindRadioClose(IntPtr search);
    [DllImport("bthprops.cpl",SetLastError=true)] static extern IntPtr BluetoothFindFirstDevice(ref DeviceSearch search,ref DeviceInfo info);
    [DllImport("bthprops.cpl",SetLastError=true)] static extern bool BluetoothFindNextDevice(IntPtr find,ref DeviceInfo info);
    [DllImport("bthprops.cpl")] static extern bool BluetoothFindDeviceClose(IntPtr find);

    public static IReadOnlyList<NetworkAdapterInfo> Adapters()
    {
        var adapters=NetworkAdapterInfo.GetAll().ToList();
        var search=new RadioSearch{Size=(uint)Marshal.SizeOf<RadioSearch>()};
        IntPtr find=0;
        try{
            find=BluetoothFindFirstRadio(ref search,out var radio);
            using(radio){if(find!=0)BluetoothFindRadioClose(find);}
        }catch(DllNotFoundException){ } // Windows editions without Bluetooth still offer NICs.
        adapters.Add(new(NetworkAdapterInfo.BluetoothId,"蓝牙","Windows Bluetooth Classic","Bluetooth","",find!=0,false));
        return adapters;
    }
    public static Task<IReadOnlyList<Device>> DiscoverAsync(CancellationToken token) =>
        Task.Run<IReadOnlyList<Device>>(()=>
        {
            var results=new List<Device>();
            var search=new DeviceSearch{ Size=(uint)Marshal.SizeOf<DeviceSearch>(),Authenticated=1,Remembered=1,Unknown=1,Connected=1,Inquiry=1,Timeout=3 };
            var info=new DeviceInfo{Size=(uint)Marshal.SizeOf<DeviceInfo>(),Times=new ushort[16],Name=""};
            var find=BluetoothFindFirstDevice(ref search,ref info);
            if(find==0){
                int error=Marshal.GetLastWin32Error();
                if(error!=259)throw new Win32Exception(error,"无法搜索蓝牙设备");
                return results;
            }
            try
            {
                do {
                    token.ThrowIfCancellationRequested();
                    if(!info.Name.StartsWith(Prefix,StringComparison.Ordinal))continue;
                    string id=info.Name[Prefix.Length..];
                    if(id.Length!=32 || !id.All(Uri.IsHexDigit))continue;
                    string mac=info.Address.ToString("X12");
                    results.Add(new(id,"RP2350B-Plus-W","","BT-"+mac,1,"Bluetooth",mac));
                }while(BluetoothFindNextDevice(find,ref info));
            }
            finally{BluetoothFindDeviceClose(find);}
            return results;
        },token).WaitAsync(token);

    public static bool IsAddress(string address)=>address.StartsWith("BT-",StringComparison.Ordinal)
        && address.Length==15 && address.AsSpan(3).IndexOfAnyExcept("0123456789abcdefABCDEF")<0;

    // Windows ws2bth.h packs SOCKADDR_BTH on a one-byte boundary.
    sealed class Endpoint(ulong address,byte channel):EndPoint
    {
        public override AddressFamily AddressFamily=>(AddressFamily)32;
        public override SocketAddress Serialize(){
            var sa=new SocketAddress(AddressFamily,30);
            for(int i=0;i<6;i++)sa[2+i]=(byte)(address>>(8*i));
            sa[26]=channel;
            return sa;
        }
        public override EndPoint Create(SocketAddress sa){
            ulong value=0;for(int i=0;i<6;i++)value|=(ulong)sa[2+i]<<(8*i);
            return new Endpoint(value,sa[26]);
        }
    }
    public static Task<Stream> OpenAsync(string address,CancellationToken token) => OpenChannelAsync(address,1,token);
    public static async Task<Stream> OpenAudioAsync(string address,bool capture,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try {return await OpenChannelAsync(address,capture?(byte)3:(byte)2,timeout.Token).ConfigureAwait(false);}
        catch(SocketException e)when(e.SocketErrorCode==SocketError.AddressAlreadyInUse)
        {
            throw new IOException("蓝牙数据通道仍在使用中，请停止原来的传输并稍后重试。",e);
        }
        catch(Exception e)when(!token.IsCancellationRequested && e is SocketException or OperationCanceledException)
        {
            throw new IOException("蓝牙数据通道连接失败。请在 Windows 蓝牙设置中配对同一块 SoundConvert 开发板，或切回 Wi-Fi。",e);
        }
    }
    static async Task<Stream> OpenChannelAsync(string address,byte channel,CancellationToken token)
    {
        if(!IsAddress(address))throw new ArgumentException("蓝牙设备地址无效。");
        var endpoint=new Endpoint(ulong.Parse(address.AsSpan(3),NumberStyles.HexNumber,CultureInfo.InvariantCulture),channel);
        var socket=new Socket(endpoint.AddressFamily,SocketType.Stream,(ProtocolType)Rfcomm);
        try {
            socket.SetSocketOption((SocketOptionLevel)Rfcomm,(SocketOptionName)unchecked((int)0x80000001),1);
            socket.SetSocketOption((SocketOptionLevel)Rfcomm,(SocketOptionName)2,1);
            // The Bluetooth provider supports ordinary connect, independently of ConnectEx.
            await Task.Run(()=>socket.Connect(endpoint),token).WaitAsync(token).ConfigureAwait(false);
            if(channel==3){
                // Limit queued microphone history on providers which support
                // SO_SNDBUF. Do not block the capture callback on a slow radio.
                try{socket.SendBufferSize=896;}catch(SocketException){}
                try{socket.SendTimeout=1000;}catch(SocketException){}
            }
            return new NetworkStream(socket,ownsSocket:true);
        }catch{socket.Dispose();throw;}
    }
}
