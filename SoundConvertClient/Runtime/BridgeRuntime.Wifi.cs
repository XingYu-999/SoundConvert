using System.Text;
using System.Text.Json;
using UsbAudioBridge;

namespace SoundConvertClient;

public sealed partial class BridgeRuntime
{
    readonly Func<string?,PcWifi?> readPcWifi;
    bool wirelessSupported,wifiAutoFollow;
    string pcWifiNeedsKey="";
    public string PcWifiNeedsKey{get=>pcWifiNeedsKey;private set=>Set(ref pcWifiNeedsKey,value);}
    string wifiStatus="",followHint="",lastPcNetwork="";
    DateTimeOffset nextWifiPoll;
    public bool WirelessSupported{get=>wirelessSupported;private set=>Set(ref wirelessSupported,value);}
    public bool WifiAutoFollow{get=>wifiAutoFollow;private set=>Set(ref wifiAutoFollow,value);}
    public string WifiStatus{get=>wifiStatus;private set=>Set(ref wifiStatus,value);}
    string bluetoothAudioAddress="";
    string? bluetoothAudioDeviceId;
    public bool BluetoothAudioAvailable=>bluetoothAudioAddress.Length!=0;
    public bool BluetoothAudioEnabled
    {
        get=>BluetoothAudioAvailable && bluetoothAudioDeviceId==DeviceIdentity;
        set{
            if(value==BluetoothAudioEnabled)return;
            if(!BluetoothAudioAvailable)throw new InvalidOperationException("请通过网卡连接支持蓝牙透传的无线板。");
            bluetoothAudioDeviceId=value?DeviceIdentity:null;
            Changed(nameof(BluetoothAudioEnabled));
            if(!initializing)LocalStore.SaveSettings(CurrentSettings());
        }
    }
    void SetBluetoothAudioAddress(string address)
    {
        bluetoothAudioAddress=address;
        Changed(nameof(BluetoothAudioAvailable));Changed(nameof(BluetoothAudioEnabled));
    }
    void RequireAudioTransport(){
        if(BluetoothPath)throw new InvalidOperationException("音频转发需要网卡连接，请通过开发板 IP 连接。");
    }
    void ResetWifiState(){
        SetBluetoothAudioAddress("");
        WirelessSupported=WifiAutoFollow=false;PcWifiNeedsKey="";WifiStatus=lastPcNetwork=followHint="";nextWifiPoll=default;
    }
    async Task RefreshWifiAsync(bool follow)
    {
        if(!WirelessSupported)return;
        var data=await Session.RequestAsync("WIFI_STATUS");
        WifiAutoFollow=data.GetProperty("auto_follow").GetBoolean();
        var hex=String(data,"ssid_hex","");
        string stage=String(data,"stage",""),error=String(data,"error","OK");
        string ssid=String(data,"ssid",hex);
        string detail=stage switch {
            "APPLYING"=>"准备切换网络","ASSOCIATING"=>"正在连接接入点","ADDRESSING"=>"正在获取 IP",
            "COMMITTED"=>"配置已保存","ROLLED_BACK"=>"已恢复原网络","BACKOFF"=>"等待重试",_=>""
        };
        if(follow && WifiAutoFollow && CanManage){
            try{
                var pc=await Task.Run(()=>readPcWifi(SelectedSearchAdapter?.Id));
                if(pc==null){PcWifiNeedsKey="";lastPcNetwork="";followHint="电脑当前没有唯一可用的 Wi-Fi 连接。";}
                else if(!pc.Supported){PcWifiNeedsKey="";lastPcNetwork="";followHint="当前电脑网络需要开放网络或 WPA2-Personal/AES 才能配网。";}
                else if(pc.SsidHex!=lastPcNetwork){
                    PcWifiNeedsKey="";
                    if(!pc.SsidHex.Equals(hex,StringComparison.OrdinalIgnoreCase)){
                        try{
                            await Session.RequestAsync("WIFI_JOIN",new{follow=true,ssid_hex=pc.SsidHex,open=pc.Open});
                            followHint="正在连接电脑所在 Wi-Fi。";
                        }catch(DeviceException ex) when(ex.Code=="PASSWORD_REQUIRED"){
                            PcWifiNeedsKey=pc.SsidHex;
                            followHint=$"首次连接 {Encoding.UTF8.GetString(Convert.FromHexString(pc.SsidHex))} 需要输入 Wi-Fi 密码。";
                        }
                    }else followHint="";
                    lastPcNetwork=pc.SsidHex;
                }else if(stage=="COMMITTED"&&pc.SsidHex.Equals(hex,StringComparison.OrdinalIgnoreCase))followHint="";
                else if(stage=="ROLLED_BACK" && error=="AUTH_FAILED" && !pc.Open && !pc.SsidHex.Equals(hex,StringComparison.OrdinalIgnoreCase)){
                    PcWifiNeedsKey=pc.SsidHex;followHint="密码验证失败，可重新输入电脑 Wi-Fi 的密码。";
                }
            }catch(System.ComponentModel.Win32Exception ex){
                followHint=ex.NativeErrorCode==5?"Windows 未授权读取当前 Wi-Fi，请检查位置访问权限或手动选择网络。":"电脑 Wi-Fi 状态暂不可用。";
            }
        }
        WifiStatus=string.Join(" · ",new[]{ssid.Length==0?"尚未保存 Wi-Fi":ssid,
            data.GetProperty("ready").GetBoolean()?String(data,"ip",""):"未取得地址",detail,
            error=="OK"?"":error,WifiAutoFollow?followHint:""}.Where(s=>s.Length!=0));
    }
    public async Task<string> WifiActionAsync(string identity,string action,JsonElement args)
    {
        string result="";
        await ExecuteOperationAsync(async ()=>{
            if(!WirelessSupported || Session.DeviceId!=identity)throw new IOException("设备已更换，请重新打开无线设置。");
            EnsureOwner();
            switch(action){
            case "scan":
                await Session.RequestAsync("WIFI_SCAN_START");
                var items=new List<JsonElement>();int cursor=0;
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token)){
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    while(true){
                        var page=await Session.RequestAsync("WIFI_SCAN_RESULTS",new{cursor},ct:timeout.Token);
                        items.AddRange(page.GetProperty("items").EnumerateArray().Select(x=>x.Clone()));
                        cursor=page.GetProperty("next_cursor").GetInt32();
                        if(page.GetProperty("done").GetBoolean())break;
                        await Task.Delay(200,timeout.Token);
                    }
                }
                result=JsonSerializer.Serialize(items);break;
            case "follow":
                await Session.RequestAsync("WIFI_SET_AUTO",new{enabled=args.GetProperty("enabled").GetBoolean()});
                PcWifiNeedsKey=lastPcNetwork=followHint="";await RefreshWifiAsync(true);break;
            case "joinPc":
                var current=await Task.Run(()=>readPcWifi(SelectedSearchAdapter?.Id));
                if(!WifiAutoFollow || current==null || current.Open || !current.Supported ||
                    current.SsidHex!=PcWifiNeedsKey || current.SsidHex!=args.GetProperty("ssid_hex").GetString())
                    throw new InvalidOperationException("电脑当前 Wi-Fi 已变化，请等待状态更新。");
                goto case "join";
            case "join":
                PcWifi? pc=null;
                if(WifiAutoFollow){
                    try{pc=await Task.Run(()=>readPcWifi(SelectedSearchAdapter?.Id));}
                    catch(System.ComponentModel.Win32Exception){ }
                }
                bool pauseFollow=pc!=null && !pc.SsidHex.Equals(args.GetProperty("ssid_hex").GetString(),StringComparison.OrdinalIgnoreCase);
                await Session.RequestAsync("WIFI_JOIN",new{candidate=args,pause_follow=pauseFollow});
                if(pc!=null)lastPcNetwork=pc.SsidHex;
                PcWifiNeedsKey="";
                followHint="";nextWifiPoll=default;
                result=BluetoothPath?"已开始试连，取得地址后自动保存。":"已开始试连。切换网络会断开 TCP，可通过新网络重新搜索；失败时开发板会恢复原网络。";
                if(pauseFollow)result+=" 连接成功后将暂停自动跟随，可随时重新开启。";
                break;
            default:throw new ArgumentException("未知的 Wi-Fi 操作。");
            }
        });
        return result;
    }
}
