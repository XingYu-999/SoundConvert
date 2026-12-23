using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SoundConvertClient;
using UsbAudioBridge;

internal static partial class Program
{
    static async Task RunWiredPlayback(MainWindow main,string local,string address,string identity)
    {
        string serial;
        await using(var session=new ControlSession()){
            await session.ConnectAsync(address,49161,default,local);
            var info=await session.RequestAsync("GET_INFO");
            var usb=info.GetProperty("usb");
            if(!session.IsOwner || session.DeviceId!=identity ||
                info.GetProperty("model").GetString()!=FirmwareBoard.Wired.Model ||
                info.GetProperty("firmware").GetString()!=BundledFirmware.WiredRelease ||
                !usb.GetProperty("mounted").GetBoolean() || usb.GetProperty("streaming").GetBoolean() ||
                info.GetProperty("capture").GetProperty("active").GetBoolean() ||
                (await session.RequestAsync("GET_STATS")).GetProperty("stream_running").GetBoolean())
                throw new InvalidOperationException("Expected an idle, matching, mounted wired board.");
            serial=usb.GetProperty("serial").GetString()!;
        }
        var usbEndpoint=await UsbEndpointIdentity.FindAsync(serial);
        if(!usbEndpoint.Available)throw new IOException(usbEndpoint.Reason);
        var headphones=WindowsAudio.Endpoints().First(x=>x.HeadphoneFormFactor && !UsbEndpointIdentity.IsBoardOrUnverified(x.Id,null));
        LocalStore.SaveSettings(new(SchemaVersion:2,OutputId:headphones.Id,ConnectionAnnouncementEnabled:false,
            AutoConnectLastDevice:false,AutoReconnectEnabled:false,Muted:true,Processing:new(OutputLimitEnabled:true,OutputGainLimit:0)));
        var vm=Model(main);
        async Task Wait(Func<bool> done,string step){
            var timer=Stopwatch.StartNew();
            while(!done() && timer.Elapsed.TotalSeconds<20)await Task.Delay(100);
            if(!done())throw new TimeoutException(step+" "+vm.Status+" "+vm.GlobalError);
        }
        async Task Capture(string filename,ThemeVariant theme){
            ((App)Application.Current!).SelectTheme(theme);
            await Task.Delay(350);
            using var bitmap=new RenderTargetBitmap(new PixelSize((int)main.Bounds.Width,(int)main.Bounds.Height));
            bitmap.Render(main);
            bitmap.Save(Path.Combine(output,filename+".png"),new PngBitmapEncoderOptions());
        }
        await vm.InitializeAsync();
        await Wait(()=>vm.EngineProcessId>0&&!vm.IsBusy&&vm.Muted&&vm.OutputLimitEnabled&&vm.OutputGainLimit==0 &&
            vm.SearchAdapters.Any(a=>a.Address==local)&&vm.SelectedOutput?.DeviceId==headphones.Id,"muted engine startup");
        var adapter=vm.SearchAdapters.Single(a=>a.Address==local);
        var client=(EngineClient)Field(vm,"client");
        var response=await client.RequestAsync(new("connect",Value:EngineProtocol.Json(
            new ConnectRequest(Guid.NewGuid().ToString("N"),address,49161,EngineProtocol.AdapterKey(adapter),identity))));
        if(!response.Ok)throw new IOException(response.Error);
        await Wait(()=>vm.IsMonitoring && vm.CanManage && !vm.IsBusy && vm.DeviceIdentity==identity && vm.Muted,"wired monitor");
        Check(vm.FirmwareVersion==BundledFirmware.WiredRelease && !vm.FirmwareMaintenanceOnly,"paired firmware",vm.FirmwareVersion);
        vm.Navigate("播放");
        // The engine may re-enumerate USB to select the supported formats.
        // Recheck the physical serial after the new endpoint has settled.
        for(int attempt=0;attempt<20;attempt++){
            await Task.Delay(350);
            usbEndpoint=await UsbEndpointIdentity.FindAsync(serial);
            if(usbEndpoint.Available && usbEndpoint.EndpointId is {} id && UsbEndpointIdentity.IsEndpointForSerial(id,serial))
                break;
        }
        if(!usbEndpoint.Available || usbEndpoint.EndpointId is not {} source)throw new IOException(usbEndpoint.Reason);
        using var stop=new CancellationTokenSource();
        var tone=WindowsAudio.ToneAsync(source,90,new(48000,24),null,stop.Token);
        try {
            await Wait(()=>vm.IsListening && vm.HasPlaybackMetrics && vm.AudioStats.StartsWith('{'),"USB playback");
            var controls=main.GetVisualDescendants();
            controls.OfType<Expander>().Single(x=>x.Name=="EnhancementExpander").IsExpanded=true;
            await Task.Delay(300);
            vm.AudioProcessingEnabled=true;
            var slider=main.GetVisualDescendants().OfType<Slider>().Single(s=>s.Name=="DetailAmount");
            await Wait(()=>slider.IsEffectivelyEnabled,"enable DSP");
            slider.Value=.35;
            await Wait(()=>vm.AudioProcessingStatus.Contains("高频补全") &&
                LocalStore.LoadSettings(false).Processing is {Enabled:true,DetailAmount:>.34 and <.36},"DSP round trip");
            Check(vm.Muted && vm.OutputGainLimit==0,"live front end, engine and saved DSP state agree");
            await Capture("enhancement",ThemeVariant.Dark);
            main.GetVisualDescendants().OfType<Expander>().Single(x=>x.Name=="EnhancementExpander").IsExpanded=false;
            await Task.Delay(18000);
            if(tone.IsCompleted)await tone;
            await Capture("playback",ThemeVariant.Light);
            await Capture("playback-dark",ThemeVariant.Dark);
            vm.Navigate("主页");
            await Capture("overview",ThemeVariant.Light);
            await Capture("overview-dark",ThemeVariant.Dark);
            vm.Navigate("播放");
            await Task.Delay(15000);
            if(tone.IsCompleted)await tone;
            await File.WriteAllTextAsync(Path.Combine(output,"audio.json"),vm.AudioStats);
            using var stats=JsonDocument.Parse(vm.AudioStats);
            long Count(string key)=>stats.RootElement.GetProperty(key).GetInt64();
            Check(Count("rendered_frames")>30*Count("output_sample_rate") && vm.IsListening && vm.IsConnectionReady,
                "production engine rendered at least 30 seconds",vm.OutputBackend);
            Check(Count("output_underrun_callbacks")==0 && Count("overflows")==0 && Count("missing_frames")==0,
                "monitor continuity",vm.IntegrityText);
            var cadence=PlaybackCadence.For(AudioTransportCodec.Pcm,false,false);
            Check(vm.IntegrityText.Contains("有线补发请求") && vm.AutoBufferEnabled && vm.AutoSendIntervalEnabled &&
                vm.IntervalSliderMs is 1 or 2 && vm.BufferSliderMs>=cadence.MinimumBuffer && vm.BufferSliderMs<=cadence.MaximumBuffer,
                "negotiated wired repair and automatic budgets",$"{vm.BufferSliderMs} ms / {vm.IntervalSliderMs} ms");
        }
        finally {
            await vm.StopListening();
            stop.Cancel();
            await tone;
        }
    }
}
