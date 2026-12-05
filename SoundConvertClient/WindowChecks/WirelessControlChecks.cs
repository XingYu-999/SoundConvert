using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SoundConvertClient;
using SoundConvertClient.Views;
using UsbAudioBridge;

internal static class WirelessControlChecks
{
    sealed class SilentAudio : IAudioOutputControl,IAudioInputControl
    {
        public IReadOnlyList<OutputEndpoint> Endpoints()=>[];
        IReadOnlyList<InputEndpoint> IAudioInputControl.Endpoints()=>[];
        public Task<OutputSnapshot> ReadAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
        Task<InputSnapshot> IAudioInputControl.ReadAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
        public Task WriteAsync(string id,double percent,bool muted,CancellationToken ct)=>throw new NotSupportedException();
        public IInputCapture CreateCapture(string id)=>throw new NotSupportedException();
    }
    static async Task ServeAsync(TcpListener listener,string id,bool wireless,CancellationToken ct,string? firmware=null)
    {
        using var socket=await listener.AcceptTcpClientAsync(ct);
        var stream=socket.GetStream();
        bool follow=true,joined=false,running=false;
        while(!ct.IsCancellationRequested){
            ControlFrame frame;
            try{frame=await Wire.ReadAsync(stream,ct);}catch(EndOfStreamException){return;}
            using var json=JsonDocument.Parse(frame.Payload);
            var request=json.RootElement;
            if(request.GetProperty("op").GetString()=="WIFI_JOIN"){
                var args=request.GetProperty("args");
                if(args.TryGetProperty("follow",out _)){
                    if(args.GetProperty("ssid_hex").GetString()!="5043")throw new InvalidDataException("Wrong PC SSID");
                    var rejected=JsonSerializer.SerializeToUtf8Bytes(new{ok=false,code="PASSWORD_REQUIRED",message=""});
                    await stream.WriteAsync(Wire.Control(2,frame.RequestId,frame.Sequence,42,rejected),ct);continue;
                }
                var candidate=args.GetProperty("candidate");
                if(candidate.GetProperty("ssid_hex").GetString()!="5043"||candidate.GetProperty("password").GetString()!="fixture-only")
                    throw new InvalidDataException("First-time PC network credentials mismatch");
                joined=true;
            }
            if(firmware!=null && request.GetProperty("op").GetString() is not ("HELLO" or "GET_INFO" or "OTA_INFO"))
                throw new InvalidOperationException("Normal operation reached incompatible fixture: "+request.GetProperty("op"));
            object data=request.GetProperty("op").GetString() switch{
                "HELLO"=>new{device_id=id,boot_id="42",protocol=1,connection_mode="open",owner=true},
                "GET_INFO" or "GET_STATUS"=>new{model=wireless?FirmwareBoard.Wireless.Model:FirmwareBoard.Wired.Model,firmware_version=firmware??BundledFirmware.ReleaseFor(wireless?FirmwareBoard.Wireless.Model:FirmwareBoard.Wired.Model),usb_emulation=new{state=running?"RUNNING":"STOPPED",revision="1"}},
                "USB_EMULATION_START" when !running=>new{enabled=running=true},
                "USB_EMULATION_STOP" when running=>new{enabled=running=false},
                "GET_CONFIG"=>new{usb=new{product_name="Fixture",formats_mask=1},network=new{mode="dhcp"}},
                "GET_CAPABILITIES" when wireless=>new{wifi_control_v1=true,timed_send_v1=true,audio_codecs=new[]{"pcm","ima_adpcm","sbc"},clock_observation_v1=false},
                "WIFI_STATUS" when wireless=>new{ready=true,auto_follow=follow,ssid=joined?"PC":"Lab",ssid_hex=joined?"5043":"4C6162",ip="192.0.2.7"},
                "WIFI_SCAN_RESULTS" when wireless=>new{done=true,next_cursor=1,items=new[]{new{ssid_hex="4C6162",auth=5,rssi=-48,channel=6}}},
                "WIFI_SET_AUTO" when wireless=>new{enabled=follow=request.GetProperty("args").GetProperty("enabled").GetBoolean()},
                "WIFI_SCAN_START" or "WIFI_JOIN" when wireless=>new{},
                "GET_CAPABILITIES"=>new{timed_send_v1=true,audio_codecs=new[]{"pcm","ima_adpcm","sbc"}},
                "GET_STATS"=>new{},
                var op=>throw new InvalidDataException($"Unexpected request {op}")
            };
            var payload=JsonSerializer.SerializeToUtf8Bytes(new{ok=true,data});
            await stream.WriteAsync(Wire.Control(2,frame.RequestId,frame.Sequence,42,payload),ct);
        }
    }
    static async Task CheckAudioUi(BridgeRuntime runtime,Action<bool,string> check,string output)
    {
        var audio=new AudioPage{DataContext=runtime};
        var window=new Window{Width=1100,Height=900,Content=new ScrollViewer{Content=audio},ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-10000,-10000)};
        window.Show();
        try{
            audio.GetVisualDescendants().OfType<Expander>().First(x=>x.Header?.ToString()=="高级稳定性设置").IsExpanded=true;
            await Task.Delay(120);window.UpdateLayout();
            var buffer=audio.FindControl<Slider>("MaximumBufferInput")!;var interval=audio.FindControl<Slider>("SendIntervalSlider")!;
            check(runtime.AutoBufferEnabled&&runtime.AutoSendIntervalEnabled&&runtime.TimedSendActive&&!buffer.IsEffectivelyEnabled&&!interval.IsEffectivelyEnabled,"all three automatic defaults and live slider states");
            var fallback=audio.FindControl<CheckBox>("AllowCodecFallbackSwitch")!;
            check(fallback.IsEffectivelyVisible && fallback.IsChecked==true && runtime.AllowCodecFallback,"wireless codec fallback is on by default");
            fallback.IsChecked=false;await Task.Delay(550);
            check(!runtime.AllowCodecFallback && !LocalStore.LoadSettings(false).AllowCodecFallback,"turning optional fallback off is persisted");
            fallback.IsChecked=true;
            audio.FindControl<CheckBox>("AutoBufferSwitch")!.IsChecked=false;
            audio.FindControl<CheckBox>("AutoIntervalSwitch")!.IsChecked=false;
            await Task.Delay(40);buffer.Value=112;interval.Value=7;await Task.Delay(40);
            check(buffer.IsEffectivelyEnabled&&interval.IsEffectivelyEnabled&&runtime.MaximumBufferMs==112&&runtime.SendIntervalMs==7,"manual horizontal sliders reach runtime");
            var codecs=audio.FindControl<ComboBox>("TransportCodecSelector")!;
            foreach(int index in new[]{0,1,2}){
                codecs.SelectedIndex=index;await Task.Delay(20);
                check(runtime.TimedSendActive&&runtime.TransportCodecIndex==index&&codecs.IsEffectivelyVisible,"timing stays available for codec "+index);
            }
            audio.FindControl<CheckBox>("AutoBufferSwitch")!.IsChecked=true;
            audio.FindControl<CheckBox>("AutoIntervalSwitch")!.IsChecked=true;
            await Task.Delay(60);window.UpdateLayout();
            using var bitmap=new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1100,900));
            bitmap.Render(window);bitmap.Save(Path.Combine(output,"adaptive-playback.png"),new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            var controls=buffer.GetVisualAncestors().OfType<StackPanel>().First();
            var origin=controls.TranslatePoint(new Point(0,0),window)!.Value;
            using var detail=new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Math.Ceiling(controls.Bounds.Width)+32,(int)Math.Ceiling(controls.Bounds.Height)+32));
            using(var drawing=detail.CreateDrawingContext()){
                drawing.FillRectangle(Avalonia.Media.Brushes.White,new Rect(detail.Size));
                drawing.DrawImage(bitmap,new Rect(origin,controls.Bounds.Size),new Rect(new Point(16,16),controls.Bounds.Size));
            }
            detail.Save(Path.Combine(output,"adaptive-controls.png"),new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }finally{window.Close();}
    }

    public static async Task RunAsync(Action<bool,string> check,string output)
    {
        var adapter=new NetworkAdapterInfo("test","测试网卡","Loopback","127.0.0.1","255.0.0.0",true,true);
        var headphones=new OutputEndpoint("phones","耳机");
        var system=new OutputEndpoint("windows-system-default","默认","speaker");
        check(OutputEndpoint.Preferred([headphones,system])==system &&
              OutputEndpoint.Preferred([headphones,system],"stale")==system &&
              OutputEndpoint.Preferred([headphones,system],"phones")==headphones,"Windows default fallback and explicit override");
        var audio=new SilentAudio();
        await using var runtime=new BridgeRuntime(audio,()=>[adapter],audio,readPcWifi:_=>new PcWifi("5043",false,true));
        var page=new DevicesPage{DataContext=runtime};
        var window=new Window{Content=page,ShowActivated=false,ShowInTaskbar=false,Position=new PixelPoint(-10000,-10000)};
        window.Show();window.UpdateLayout();
        try{
            var wifi=page.GetVisualDescendants().OfType<WirelessSettings>().Single();
            foreach(bool wireless in new[]{false,true,false}){
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
                string identity=wireless?new string('a',32):new string('b',32);
                var server=ServeAsync(listener,identity,wireless,timeout.Token);
                await runtime.ConnectTargetAsync("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,EngineProtocol.AdapterKey(adapter),identity,timeout.Token);
                window.UpdateLayout();
                check(runtime.IsConnected && runtime.DeviceIdentity==identity && wifi.IsVisible==wireless,"TCP HELLO identity and capability-driven device page");
                check(runtime.UsbState=="RUNNING"&&runtime.IsMonitoring&&!runtime.IsListening,"manual connection starts emulation and awaits an output");
                await runtime.Usb(false);await runtime.Refresh();
                check(runtime.UsbState=="STOPPED"&&!runtime.IsMonitoring,"manual stop survives status refresh");
                check(runtime.TimedSendSupported&&runtime.CodecFallbackSupported,"timed sending and codec fallback capability available on "+(wireless?"wireless":"wired")+" firmware");
                if(wireless){
                    await CheckAudioUi(runtime,check,output);
                    check(runtime.WifiAutoFollow && runtime.WifiStatus.Contains("192.0.2.7"),"Wireless default and board address");
                    while(runtime.PcWifiNeedsKey.Length==0)await Task.Delay(40,timeout.Token);
                    check(runtime.PcWifiNeedsKey=="5043","Automatic follow detects the PC SSID and asks for its first password");
                    await runtime.WifiActionAsync(identity,"joinPc",EngineProtocol.Json(new{ssid_hex="5043",password="fixture-only"}));
                    string rows=await runtime.WifiActionAsync(identity,"scan",EngineProtocol.Json(new{}));
                    using var scanned=JsonDocument.Parse(rows);
                    check(scanned.RootElement[0].GetProperty("channel").GetInt32()==6,"Wireless scan over TCP");
                    await runtime.WifiActionAsync(identity,"follow",EngineProtocol.Json(new{enabled=false}));
                    check(!runtime.WifiAutoFollow,"Follow switch reads board acknowledgement");
                }
                await runtime.Disconnect();
                await server.WaitAsync(timeout.Token);
                check(!wifi.IsVisible&&!runtime.WirelessSupported,"Disconnect clears wireless controls");
            }
            foreach(string version in new[]{"V0.13.6","V99.0.0"}){
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
                string id=new string('c',32);var server=ServeAsync(listener,id,true,timeout.Token,version);
                await runtime.ConnectTargetAsync("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,EngineProtocol.AdapterKey(adapter),id,timeout.Token);
                check(runtime.IsConnected && runtime.FirmwareMaintenanceOnly && !runtime.CanManage && runtime.CanUpgradeConnectedFirmware &&
                    runtime.FirmwareCompatibilityHint.Contains(version),"incompatible "+version+" keeps maintenance and shows target version");
                try{await runtime.Query("GET_STATS");throw new Exception("Business request accepted");}catch(InvalidOperationException){}
                check(!runtime.IsMonitoring,"incompatible board cannot start playback");
                await runtime.Disconnect();await server.WaitAsync(timeout.Token);
            }
        }finally{window.Close();}
    }
}
