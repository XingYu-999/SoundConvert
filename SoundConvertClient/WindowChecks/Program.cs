using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using SoundConvertClient;

internal static partial class Program
{
    static readonly List<object> results = [];
    static string output = "";
    static bool passed = true;
    static bool hold,provisioning;

    [STAThread]
    public static int Main(string[] args)
    {
        output = Path.GetFullPath(args.FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/tray-window-checks"));
        Directory.CreateDirectory(output);
        bool wireless=args.Contains("--wireless-control");
        bool lanFirmware=args.Contains("--lan-firmware");
        bool usbInstalled=args.Contains("--usb-installed");
        bool appearance=args.Contains("--appearance");
        bool wiredPlayback=args.Length==5 && args[1]=="--wired-playback";
        bool physicalFirmware=args.Length==6 && args[1]=="--flash-connected";
        provisioning=args.Contains("--provisioning");
        hold = args.Length == 0 || args.Contains("--hold");
        Environment.SetEnvironmentVariable("UAB_UI_PREVIEW", "1");
        Environment.SetEnvironmentVariable("UAB_PREVIEW_ALLOW_WINDOWS", "1");
        Environment.SetEnvironmentVariable("UAB_PREVIEW_DATA", Path.Combine(output, "data"));
        // Only explicitly targeted physical checks start an engine.
        LocalStore.SaveSettings(new(Address: "192.0.2.1", StartInTray: true, MinimizeToTray: true, SchemaVersion: 2));
        App.WindowCreated += window =>
        {
            if(!provisioning&&!wireless&&!lanFirmware&&!usbInstalled&&!physicalFirmware&&!appearance&&!wiredPlayback)Prepare(window);else{window.ShowActivated=false;window.Position=new PixelPoint(-10000,-10000);}
            bool ran = false;
            window.Opened += async (_, _) =>
            {
                if (ran) return;
                ran = true;
                if(Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    throw new InvalidOperationException("A desktop lifetime is required.");
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try {
                    if(wiredPlayback)await RunWiredPlayback(window,args[2],args[3],args[4]);
                    else if(appearance)await RunAppearance(window);
                    else if(usbInstalled)await RunInstalledUsb(window,args);
                    else if(physicalFirmware)await RunPhysicalFirmware(window,args);
                    else if(lanFirmware)await RunLanFirmware(window,args[^1]);
                    else if(wireless)await WirelessControlChecks.RunAsync((ok,name)=>Check(ok,name),output);
                    else if(provisioning)await RunProvisioning(window);
                    else await Run(window);
                }
                catch (Exception error) { Check(false, "unexpected exception", error.ToString()); }
                finally
                {
                    File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                    {
                        ok = passed, results,
                        scope = wiredPlayback ? "Isolated desktop and production engine, 48 kHz USB test tone and muted local monitor." :
                            appearance ? "Windows title bar, themes and playback controls with isolated sample data." :
                            usbInstalled ? "USB window defaults, installed files, board matching and version ordering. No firmware writes." : physicalFirmware ? "Physical board firmware transfer through the connected device button, production desktop and engine." : lanFirmware ? "Desktop LAN firmware tab, package selection and target guard without a board." : wireless ? "Production device page and runtime, same NIC, two TCP board fixtures, Wi-Fi scan/control and disconnect. No radio or physical audio." : provisioning ? "Real Avalonia USB provisioning window, no device, masked password, disabled writes, normal and minimum widths. No serial I/O or board acceptance." : "Real Windows/Avalonia windows and notification icon callback messages; startup, minimize, close, restore and single-instance IPC. Engine initialization suppressed; isolated settings, no board/audio or login registration."
                    }, new JsonSerializerOptions { WriteIndented = true }));
                    if (!hold)
                    {
                        await window.ExitAsync();
                        desktop.Shutdown(passed ? 0 : 1);
                    }
                }
            };
        };
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(["--tray"]);
        return passed ? 0 : 1;
    }

    static object Field(object value, string name) => value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(value)!;
    static void SetField(object value, string name, object state) => value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(value, state);
    static MainViewModel Model(MainWindow window) => (MainViewModel)window.DataContext!;
    static void Set(MainWindow window, string name, bool value) => ((Dictionary<string, JsonElement>)Field(Model(window), "values"))[name] = EngineProtocol.Json(value);

    static void Prepare(MainWindow window)
    {
        // Enable production window/tray behavior after preview mode has selected the isolated store.
        // Suppress only backend initialization; hide/show handlers and the native tray remain real.
        SetField(window, "preview", false);
        SetField(Model(window), "started", true);
        SetField(window, "tray", new TrayService(window, Model(window)));
        window.Position = new PixelPoint(80, 80);
        window.ShowActivated = false;
        window.ShowInTaskbar = true;
    }

    static void Check(bool condition, string name, string? detail = null)
    {
        passed &= condition;
        results.Add(new { ok = condition, name, detail });
    }

    static async Task Observe(MainWindow window, string name, bool visible)
    {
        await Task.Delay(200);
        nint handle = window.TryGetPlatformHandle()!.Handle;
        Check(window.IsVisible == visible && IsWindowVisible(handle) == visible && (!visible || !IsIconic(handle)), name,
            $"Avalonia visible={window.IsVisible}, native visible={IsWindowVisible(handle)}, state={window.WindowState}");
    }

    static async Task SelectTray(MainWindow window, uint code = 0x400)
    {
        var tray = Field(window, "tray");
        var icon = Field(tray, "icon");
        nint handle = (nint)Field(icon, "window");
        bool version4 = (bool)Field(icon, "version4");
        Check(PostMessage(handle, 0x8001, version4 ? 0u : 1u, version4 ? (nint)((1u << 16) | code) : 0x202), "native tray callback delivered");
        await Task.Delay(200);
    }

    static async Task Run(MainWindow window)
    {
        await Observe(window, "saved start-in-tray hides at startup", false);
        await SelectTray(window);
        await Observe(window, "left tray selection restores with start-in-tray still enabled", true);
        Check(Model(window).MinimizeToTray, "saved minimize-to-tray is available before the first backend snapshot");

        // Test minimize independently even if the preceding startup restoration regresses.
        Set(window, nameof(MainViewModel.StartInTray), false);
        Set(window, nameof(MainViewModel.MinimizeToTray), true);
        window.ShowFromTray();
        for (int cycle = 0; cycle < 3; cycle++)
        {
            window.WindowState = WindowState.Minimized;
            await Observe(window, $"minimize-to-tray hides, cycle {cycle}", false);
            await SelectTray(window, cycle == 1 ? 0x401u : 0x400u);
            await Observe(window, $"tray restores minimized window, cycle {cycle}", true);
        }

        Set(window, nameof(MainViewModel.StartInTray), true);
        window.WindowState = WindowState.Maximized;
        await Task.Delay(100);
        window.WindowState = WindowState.Minimized;
        await SelectTray(window);
        await Observe(window, "both tray settings permit restore", true);
        Check(window.WindowState == WindowState.Maximized, "restore preserves maximized state");

        window.Close();
        await Observe(window, "close-to-tray keeps the application alive", false);
        ((TrayService)Field(window, "tray")).ShowContextMenu(window.Position);
        await Task.Delay(200);
        var menu = ((TrayService)Field(window, "tray")).ContextMenuWindow!;
        Check(menu.IsVisible, "tray context menu opens while the main window is hidden");
        menu.FindControl<Button>("TrayOpenButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Observe(window, "tray menu opens the main window", true);
        Check(!menu.IsVisible, "opening the main window dismisses the tray menu");

        using (var instance = new SingleInstance())
        {
            Check(instance.IsPrimary, "isolated test owns the frontend instance");
            if (!instance.IsPrimary) throw new InvalidOperationException("Exit other frontend instances before running the single-instance check.");
            SingleInstance.WindowReady(window.ShowFromTray);
            window.Hide();
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SoundConvertClient.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            using var secondary = Process.Start(start)!;
            await secondary.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check(secondary.ExitCode == 0, "second frontend activates the existing instance");
            await Observe(window, "single-instance activation restores hidden main window", true);
        }

        Set(window, nameof(MainViewModel.MinimizeToTray), false);
        window.WindowState = WindowState.Minimized;
        await Task.Delay(150);
        Check(window.IsVisible && IsWindowVisible(window.TryGetPlatformHandle()!.Handle), "ordinary minimize remains in the taskbar");
        window.ShowFromTray();
        await Observe(window, "ordinary minimize can be restored", true);

        LocalStore.SaveSettings(new(StartInTray: true, SchemaVersion: 2));
        var emptyAddress = new MainWindow();
        Prepare(emptyAddress);
        emptyAddress.Show();
        await Observe(emptyAddress, "start-in-tray works without a saved device address", false);
        emptyAddress.ShowFromTray();
        await Observe(emptyAddress, "empty-address startup can be restored", true);
        await emptyAddress.ExitAsync();

        LocalStore.SaveSettings(new(StartInTray: false, SchemaVersion: 2));
        var commandLine = new MainWindow();
        Prepare(commandLine);
        commandLine.Show();
        await Observe(commandLine, "--tray requests a single startup hide", false);
        commandLine.ShowFromTray();
        await Observe(commandLine, "--tray does not hide subsequent restores", true);
        await commandLine.ExitAsync();

        window.WindowState = WindowState.Normal;
        window.ShowFromTray();
        await Task.Delay(200);
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(output, "restored-main-window.png"), new PngBitmapEncoderOptions());
    }

    static async Task RunLanFirmware(MainWindow main, string package)
    {
        var window = main.ShowFirmwareFlasher();
        try {
            window.FindControl<TabControl>("FirmwareModes")!.SelectedIndex = 1;
            await Task.Delay(150);
            var vm = window.ViewModel;
            var start = window.FindControl<Button>("StartLanFirmware")!;
            Check(start.IsEffectivelyVisible && !start.IsEffectivelyEnabled, "LAN tab visible, unchecked target blocked");
            window.FindControl<TextBox>("LanFirmwareAddress")!.Text = "invalid";
            vm.ProbeLanCommand.Execute(null);
            Check(vm.LanStatus.Contains("IPv4"), "IPv4 validation shown");
            vm.RequestLanFile = () => Task.FromResult<string?>(Path.GetFullPath(package));
            vm.ChooseLanCommand.Execute(null);
            for (int i = 0; i < 40 && !vm.CanEditLan; ++i) await Task.Delay(50);
            Check(vm.LanFileSummary.Contains("RP2350B-Plus-W") && !start.IsEffectivelyEnabled, "actual package selected, verified target still required");
            Check(!vm.UseBundledLanCommand.CanExecute(null),"bundled package requires a checked target");
            var wifi=UsbAudioBridge.FirmwareBoard.Wireless.Model;
            var wired=UsbAudioBridge.FirmwareBoard.Wired.Model;
            foreach(var (model,version,restore,action,enabled) in new[]{
                (wifi,"V0.13.6",false,"升级",true),(wifi,UsbAudioBridge.BundledFirmware.Release,true,"重新写入",true),
                (wifi,"V99.0.0",true,"回退",true),(wifi,"V99.0.0",false,"回退",false),
                (wired,UsbAudioBridge.BundledFirmware.WiredRelease,true,"重新写入",true)}){
                using var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);listener.Start();
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                string id=new string('a',32);
                async Task Serve(){
                    using var socket=await listener.AcceptTcpClientAsync(deadline.Token);var stream=socket.GetStream();
                    foreach(string op in new[]{"HELLO","OTA_INFO"}){
                        var frame=await UsbAudioBridge.Wire.ReadAsync(stream,deadline.Token);
                        using var json=JsonDocument.Parse(frame.Payload);
                        if(json.RootElement.GetProperty("op").GetString()!=op)throw new Exception("Unexpected maintenance request");
                        object data=op=="HELLO"?(object)new{protocol=1,connection_mode="open",device_id=id,boot_id="47",owner=true}:
                            new{protocol=1,board_model=model,version,slot=0,chunk_bytes=2048,trial_pending=false,signed_restore_v1=restore};
                        await stream.WriteAsync(UsbAudioBridge.Wire.Control(2,frame.RequestId,frame.Sequence,47,JsonSerializer.SerializeToUtf8Bytes(new{ok=true,data})),deadline.Token);
                    }
                }
                var server=Serve();vm.UseSelectedDevice(new(id,model,version,"127.0.0.1",
                    ((System.Net.IPEndPoint)listener.LocalEndpoint).Port,"127.0.0.1",""));vm.ProbeLanCommand.Execute(null);
                while(!vm.CanEditLan)await Task.Delay(20,deadline.Token);await server;
                if(version=="V0.13.6"){
                    vm.UseBundledLanCommand.Execute(null);
                    while(!vm.CanEditLan)await Task.Delay(20,deadline.Token);
                }
                Check(vm.LanFileSummary.Contains("内置") && vm.LanFileSummary.Contains(model) &&
                    vm.LanFileSummary.Contains(UsbAudioBridge.BundledFirmware.ReleaseFor(model)), "matching bundled LAN package for "+model);
                Check(vm.LanAction.StartsWith(action)&&vm.CanUpdateLan==enabled,"clear action and capability check: "+action+" "+version+" "+restore);
            }
            await Task.Delay(100);window.UpdateLayout();
            await vm.LoadBundledUsbAsync(UsbAudioBridge.FirmwareBoard.Wired.Model);
            Check(vm.HasFile&&vm.FileSummary.Contains(UsbAudioBridge.FirmwareBoard.Wired.Model)&&!vm.CanFlash,"bundled wired USB image still requires physical target confirmation");
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(output,"lan-firmware.png"), new PngBitmapEncoderOptions());
        } finally { window.Close(); }
    }

    static async Task RunProvisioning(MainWindow main)
    {
        main.Hide();var window=new SoundConvertClient.Views.UsbProvisioningWindow {ShowActivated=false,ShowInTaskbar=false};
        window.Show();window.Position=new PixelPoint(-10000,-10000);await Task.Delay(600);
        Check(window.FindControl<TextBox>("Password")!.PasswordChar=='●',"password is masked");
        Check(!window.FindControl<Button>("SaveButton")!.IsEnabled,"save disabled without a prepared connection");
        Check(!window.FindControl<Button>("TestButton")!.IsEnabled,"test disabled without device");
        foreach(int width in new[]{780,660})
        {
            window.Width=width;window.Height=width==660?650:850;await Task.Delay(200);
            using var bitmap=new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height));bitmap.Render(window);
            bitmap.Save(Path.Combine(output,$"usb-provisioning-{width}.png"),new PngBitmapEncoderOptions());
            Check(window.Bounds.Width>=660,"minimum width enforced",window.Bounds.ToString());
            foreach(string name in new[]{"SaveButton","RollbackButton","ExitButton"}){var button=window.FindControl<Button>(name)!;var point=button.TranslatePoint(new Point(0,0),window);Check(point is {} location&&location.X>=0&&location.X+button.Bounds.Width<=window.Bounds.Width&&location.Y>=0&&location.Y+button.Bounds.Height<=window.Bounds.Height,"fixed action visible at "+width+": "+name);}

        }
        window.Close();
    }

    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
}
