using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SoundConvertClient.Views;

public partial class WirelessSettings : UserControl
{
    sealed record Network(string Hex,string Name,int Signal,int Channel,bool Open){
        public override string ToString()=>$"{Name} · {Signal} dBm · 信道 {Channel}";
    }
    bool working;
    public WirelessSettings(){
        InitializeComponent();
        PropertyChanged+=(_,e)=>{
            if(e.Property==IsVisibleProperty && !IsVisible){
                Password.Text=Ssid.Text=Feedback.Text="";Networks.ItemsSource=null;
            }
        };
    }
    async Task Run(Func<IBridgeView,string,Task> action){
        if(working || DataContext is not IBridgeView view || !view.WirelessSupported || !view.CanManage)return;
        string id=view.DeviceIdentity;
        working=true;Editor.IsHitTestVisible=false;
        try{await action(view,id);}
        catch(Exception ex){if(view.DeviceIdentity==id)Feedback.Text=ex.Message;}
        finally{working=false;Editor.IsHitTestVisible=true;}
    }
    async void FollowClicked(object? sender,RoutedEventArgs e){
        await Run(async (view,id)=>{
            bool enabled=!view.WifiAutoFollow;
            await view.WifiActionAsync(id,"follow",EngineProtocol.Json(new{enabled}));
            Feedback.Text=enabled?"已开启自动连接。":"已关闭自动连接。";
        });
    }
    async void ScanClicked(object? sender,RoutedEventArgs e){
        await Run(async (view,id)=>{
            Feedback.Text="正在扫描附近的 2.4 GHz 网络…";
            string json=await view.WifiActionAsync(id,"scan",EngineProtocol.Json(new{}));
            if(view.DeviceIdentity!=id)return;
            var results=JsonSerializer.Deserialize<JsonElement[]>(json)!.Select(item=>{
                string hex=item.GetProperty("ssid_hex").GetString()!;
                return new Network(hex,Encoding.UTF8.GetString(Convert.FromHexString(hex)),item.GetProperty("rssi").GetInt32(),
                    item.GetProperty("channel").GetInt32(),item.GetProperty("auth").GetInt32()==0);
            }).Where(x=>x.Hex.Length>0).OrderByDescending(x=>x.Signal).DistinctBy(x=>(x.Hex,x.Open)).ToArray();
            Networks.ItemsSource=results;Feedback.Text=$"找到 {results.Length} 个有名称的网络。";
        });
    }
    void NetworkSelected(object? sender,SelectionChangedEventArgs e){
        if(Networks.SelectedItem is not Network selection)return;
        Ssid.Text=selection.Name;Security.SelectedIndex=selection.Open?1:0;Password.Text="";
    }
    async void JoinClicked(object? sender,RoutedEventArgs e)=>await JoinAsync(false);
    async void JoinPcClicked(object? sender,RoutedEventArgs e)=>await JoinAsync(true);
    async Task JoinAsync(bool pcWifi){
        await Run(async (view,id)=>{
            string name=Ssid.Text??"";
            string hex=pcWifi?view.PcWifiNeedsKey:Networks.SelectedItem is Network net && net.Name==name?net.Hex:Convert.ToHexString(Encoding.UTF8.GetBytes(name));
            if(hex.Length is <2 or >64)throw new ArgumentException("Wi-Fi 名称应占 1 至 32 字节。");
            bool open=!pcWifi&&Security.SelectedIndex==1;
            var candidate=new Dictionary<string,object>{{"ssid_hex",hex},{"security",open?"open":"wpa2_psk"},
                {"transport","wifi"},{"country","XX"},{"ipv4",new{mode="dhcp"}}};
            if(!open){
                string key=Password.Text??"";
                if(key.Length==64 && key.All(Uri.IsHexDigit))candidate["psk_hex"]=key;
                else if(key.Length is >=8 and <=63 && key.All(c=>c is >= ' ' and <= '~'))candidate["password"]=key;
                else throw new ArgumentException("请输入 8 至 63 位可打印 ASCII 密码或 64 位十六进制 PSK。");
            }
            Password.Text="";
            string message=await view.WifiActionAsync(id,pcWifi?"joinPc":"join",EngineProtocol.Json(candidate));
            if(view.DeviceIdentity==id)Feedback.Text=message;
        });
    }
}
