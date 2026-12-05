using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UsbAudioBridge;

// The WLAN service tracks media streaming requests by client handle. Keep the
// request scoped to the Wi-Fi interface carrying this playback session.
internal sealed class WifiPlaybackMode : SafeHandleZeroOrMinusOneIsInvalid
{
    public WifiPlaybackMode() : base(true) { }
    Guid adapterId;
    bool scanPaused;

    [DllImport("wlanapi.dll")]
    static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out WifiPlaybackMode handle);
    [DllImport("wlanapi.dll")]
    static extern uint WlanSetInterface(IntPtr handle, in Guid id, int opcode, int size, in int value, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    protected override bool ReleaseHandle()
    {
        const int enabled = 1;
        if (scanPaused) WlanSetInterface(handle, adapterId, 2, sizeof(int), enabled, IntPtr.Zero);
        return WlanCloseHandle(handle, IntPtr.Zero) == 0;
    }

    public static WifiPlaybackMode? TryEnable(string? local)
    {
        if (!OperatingSystem.IsWindows() || !IPAddress.TryParse(local, out var ip) || IPAddress.IsLoopback(ip)) return null;
        try
        {
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up &&
                n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip)));
            if (!Guid.TryParse(adapter?.Id, out var id) || WlanOpenHandle(2, IntPtr.Zero, out _, out var handle) != 0) return null;
            const int mediaStreamingMode = 3, enabled = 1;
            if (WlanSetInterface(handle.DangerousGetHandle(), id, mediaStreamingMode, sizeof(int), enabled, IntPtr.Zero) == 0)
            {
                const int backgroundScanEnabled = 2, disabled = 0;
                handle.adapterId = id;
                handle.scanPaused = WlanSetInterface(handle.DangerousGetHandle(), id, backgroundScanEnabled, sizeof(int), disabled, IntPtr.Zero) == 0;
                return handle;
            }
            handle.Dispose();
        }
        catch (NetworkInformationException) { }
        catch (DllNotFoundException) { }
        return null;
    }
}
