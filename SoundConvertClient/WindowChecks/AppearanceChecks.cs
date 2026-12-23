using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SoundConvertClient;
using SoundConvertClient.Controls;

internal static partial class Program
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern nint SendMessage(nint window,uint message,nint wParam,nint lParam);

    static async Task RunAppearance(MainWindow window)
    {
        var app=(App)Application.Current!;
        var title=window.GetVisualDescendants().OfType<WindowTitleBar>().Single();
        var theme=title.FindControl<Button>("ThemeButton")!;
        var maximize=title.FindControl<Button>("MaximizeButton")!;
        var vm=Model(window);
        var values=(Dictionary<string,JsonElement>)Field(vm,"values");
        SetField(vm,"backendAvailable",true);
        void Sample(string key,object value)=>values[key]=EngineProtocol.Json(value);
        Sample(nameof(vm.Status),"已连接 · W5500-EVB-Pico2");
        Sample(nameof(vm.IsConnected),true);
        Sample(nameof(vm.HeaderStatus),"W5500-EVB-Pico2");
        Sample(nameof(vm.ConnectedAddress),"192.0.2.1");
        Sample(nameof(vm.SearchAdapterSummary),"以太网");
        Sample(nameof(vm.FirmwareVersion),UsbAudioBridge.BundledFirmware.WiredRelease);
        Sample(nameof(vm.BoardUacVersion),"UAC 1.0");
        Sample(nameof(vm.BoardLinkSpeed),"Full-Speed / 12 Mbit/s");
        Sample(nameof(vm.UsbState),"运行中");
        Sample(nameof(vm.ActiveUsbDeviceProfile),"desktop_speaker");
        Sample(nameof(vm.ActualFormat),"48 kHz / 24-bit · 双声道");
        Sample(nameof(vm.PlaybackLabel),"正在监听 · 耳机");
        Sample(nameof(vm.InputStatus),"未启用");
        Sample(nameof(vm.InputName),"麦克风");
        Sample(nameof(vm.InputFormat),"48 kHz · 单声道");
        Sample(nameof(vm.BoardCaptureStatus),"等待启用麦克风传输");
        Sample(nameof(vm.BoardGainReadout),"80%");
        Sample(nameof(vm.BoardVolumePercent),80);
        Sample(nameof(vm.CanControlBoardGain),true);
        Sample(nameof(vm.CanControlOutput),true);
        Sample(nameof(vm.OutputVolume),42);
        Sample(nameof(vm.TuningStatus),"正在监测到包间隔、补发和播放欠载");
        Sample(nameof(vm.OutputName),"耳机");
        Sample(nameof(vm.OutputFormat),"48 kHz · 双声道");
        Sample(nameof(vm.ListeningButtonText),"停止输出");
        Sample(nameof(vm.IsMonitoring),true);
        Sample(nameof(vm.CanToggleListening),true);
        Sample(nameof(vm.AutoBufferEnabled),true);
        Sample(nameof(vm.AutoSendIntervalEnabled),true);
        Sample(nameof(vm.TimedSendActive),true);
        Sample(nameof(vm.TimedSendSupported),true);
        Sample(nameof(vm.TimedSendingEnabled),true);
        Sample(nameof(vm.IntervalSliderMs),1);
        Sample(nameof(vm.BufferSliderMs),36);
        Sample(nameof(vm.AudioProcessingEnabled),true);
        Sample(nameof(vm.AudioDetailAmount),.35);
        Sample(nameof(vm.AudioProcessingStatus),"高频补全 35% · CPU 实时合成 · 新增缓冲 0 帧");
        window.DataContext=null;
        window.DataContext=vm;
        await Task.Delay(280);
        Check(window.WindowDecorations==WindowDecorations.BorderOnly && window.ExtendClientAreaToDecorationsHint &&
            WindowDrawnDecorations.GetTitleBarDecorations(window)==TitleBarDecorations.None,"single custom title bar");
        Check(app.RequestedThemeVariant is null || app.RequestedThemeVariant==ThemeVariant.Default,"system theme by default");
        async Task Choose(string tag,ThemeVariant expected)
        {
            var menu=(MenuFlyout)theme.Flyout!;
            var item=menu.Items.OfType<MenuItem>().Single(i=>i.Tag?.ToString()==tag);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(220);
            Check((app.RequestedThemeVariant??ThemeVariant.Default)==expected && item.IsChecked &&
                menu.Items.OfType<MenuItem>().Count(i=>i.IsChecked)==1 &&
                File.ReadAllText(Path.Combine(LocalStore.Root,"theme.txt"))==tag,"theme selection and persistence "+tag);
        }
        async Task Capture(string name)
        {
            await Task.Delay(170);
            window.UpdateLayout();
            using var image=new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height));
            image.Render(window);
            image.Save(Path.Combine(output,name+".png"),new PngBitmapEncoderOptions());
        }
        await Choose("Light",ThemeVariant.Light);
        var background=window.Background?.ToString();
        var tray=new SoundConvertClient.Views.TrayMenuWindow {DataContext=vm,ShowActivated=false,Opacity=0};
        tray.Show();
        var traySurface=tray.FindControl<Border>("TrayCard")!;
        var trayBackground=traySurface.Background?.ToString();
        await Capture("home-light");
        vm.Navigate("播放");
        await Capture("playback-light");
        await Choose("Dark",ThemeVariant.Dark);
        Check(background!=window.Background?.ToString() && window.ActualThemeVariant==ThemeVariant.Dark,"live dark surface");
        Check(trayBackground!=traySurface.Background?.ToString() && tray.ActualThemeVariant==ThemeVariant.Dark,
            "tray and output slider follow application theme");
        tray.Close();
        await Capture("playback-dark");
        var advanced=window.GetVisualDescendants().OfType<Expander>().Single(e=>e.Name=="EnhancementExpander");
        advanced.IsExpanded=true;
        await Task.Delay(320);
        var slider=window.GetVisualDescendants().OfType<Slider>().Single(s=>s.Name=="DetailAmount");
        Check(slider.IsEffectivelyEnabled && Math.Abs(slider.Value-.35)<.001,"detail slider reads engine value");
        slider.Value=.55;
        Check(Math.Abs(vm.AudioDetailAmount-.55)<.001,"detail slider writes engine property");
        slider.Value=.35;
        advanced.BringIntoView();
        await Capture("details-dark");
        vm.Navigate("主页");
        window.Width=1050;window.Height=680;
        await Capture("home-dark-minimum");
        // At fractional DPI the 46 DIP row rounds to a whole physical pixel.
        Check(Math.Abs(title.Bounds.Width-window.Bounds.Width)*window.RenderScaling<=1.01 &&
            Math.Abs(title.Bounds.Height-46)*window.RenderScaling<=1.01,
            "title spans minimum window",$"{title.Bounds} in {window.Bounds}, scale {window.RenderScaling}");
        await Choose("Default",ThemeVariant.Default);

        var handle=window.TryGetPlatformHandle()!.Handle;
        nint ScreenPoint(Visual visual,Point point)
        {
            var p=visual.PointToScreen(point);
            return (nint)((p.X&65535)|((p.Y&65535)<<16));
        }
        var drag=ScreenPoint(title,new Point(title.Bounds.Width/2,22));
        var hit=SendMessage(handle,0x0084,0,drag); // WM_NCHITTEST
        var buttonHit=SendMessage(handle,0x0084,0,ScreenPoint(theme,new Point(24,22)));
        Check(hit==2 && buttonHit!=2,"native caption drag region excludes theme button",$"caption={hit} theme={buttonHit}");
        if(hit==2){
            window.Opacity=0;
            SendMessage(handle,0x00a3,hit,drag); // WM_NCLBUTTONDBLCLK
            await Task.Delay(240);
            Check(window.WindowState==WindowState.Maximized && maximize.Classes.Contains("restore"),"double click maximizes");
            SendMessage(handle,0x00a3,hit,ScreenPoint(title,new Point(title.Bounds.Width/2,22)));
            await Task.Delay(240);
            Check(window.WindowState==WindowState.Normal && !maximize.Classes.Contains("restore"),"double click restores");
        }
        maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(200);
        Check(window.WindowState==WindowState.Maximized,"maximize button");
        maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(200);
        Check(window.WindowState==WindowState.Normal,"restore button");
    }
}
