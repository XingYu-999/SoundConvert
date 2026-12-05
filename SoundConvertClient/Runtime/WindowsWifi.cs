using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SoundConvertClient;

public sealed record PcWifi(string SsidHex,bool Open,bool Supported);
internal static class WindowsWifi
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct InterfaceInfo
    {
        public Guid Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Description;
        public int State;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Connection
    {
        public int State,Mode;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Profile;
        public uint SsidLength;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)] public byte[] Ssid;
        public uint BssType;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=6)] public byte[] Bssid;
        public uint Phy,PhyIndex,Quality,RxRate,TxRate;
        public int Security,OneX,Auth,Cipher;
    }
    [DllImport("wlanapi")] static extern int WlanOpenHandle(uint version,IntPtr reserved,out uint negotiated,out IntPtr handle);
    [DllImport("wlanapi")] static extern int WlanEnumInterfaces(IntPtr handle,IntPtr reserved,out IntPtr list);
    [DllImport("wlanapi")] static extern int WlanQueryInterface(IntPtr handle,ref Guid id,int opcode,IntPtr reserved,out uint size,out IntPtr data,out int type);
    [DllImport("wlanapi")] static extern void WlanFreeMemory(IntPtr data);
    [DllImport("wlanapi")] static extern int WlanCloseHandle(IntPtr handle,IntPtr reserved);

    public static PcWifi? Current(string? preferredInterface)
    {
        int result=WlanOpenHandle(2,0,out _,out var handle);
        if(result==1062)return null; // WLAN AutoConfig service is stopped.
        if(result!=0)throw new Win32Exception(result);
        try {
            result=WlanEnumInterfaces(handle,0,out var list);
            if(result!=0)throw new Win32Exception(result);
            try {
                PcWifi? current=null;
                int found=0;
                for(int i=0;i<Marshal.ReadInt32(list);i++){
                    var adapter=Marshal.PtrToStructure<InterfaceInfo>(list+8+i*Marshal.SizeOf<InterfaceInfo>());
                    if(adapter.State!=1)continue;
                    result=WlanQueryInterface(handle,ref adapter.Id,7,0,out uint size,out var data,out _);
                    if(result!=0)throw new Win32Exception(result);
                    try{
                        if(size<Marshal.SizeOf<Connection>())continue;
                        var connection=Marshal.PtrToStructure<Connection>(data);
                        if(connection.SsidLength is 0 or >32)continue;
                        current=new(Convert.ToHexString(connection.Ssid.AsSpan(0,(int)connection.SsidLength)),connection.Security==0,
                            connection.Security==0 || (connection.OneX==0 && connection.Auth==7 && connection.Cipher==4));
                        if(Guid.TryParse(preferredInterface,out var preferred)&&preferred==adapter.Id)return current;
                        found++;
                    }finally{WlanFreeMemory(data);}
                }
                return found==1?current:null;
            }finally{WlanFreeMemory(list);}
        }finally{WlanCloseHandle(handle,0);}
    }
}
