using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System.Runtime.InteropServices;
namespace SoundConvertClient;

public partial class MainWindow:Window
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string name);

    static readonly uint SetupExitMessage = RegisterWindowMessage("SoundConvertClient.ExitForSetup");

    nint HandleSetupExit(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (SetupExitMessage == 0 || message != SetupExitMessage) return 0;
        handled = true;
        Dispatcher.UIThread.Post(() => { _ = ExitAsync(); });
        return 1;
    }

    readonly MainViewModel vm=new();
    readonly bool preview=Environment.GetEnvironmentVariable("UAB_UI_PREVIEW")=="1";
    readonly bool previewAutoAttach=Environment.GetEnvironmentVariable("UAB_UI_PREVIEW")=="1"&&Environment.GetEnvironmentVariable("UAB_PREVIEW_AUTOSTART")=="1";
    bool exiting,exitInProgress,startupHandled,restoringFromTray;
    WindowState restoreWindowState=WindowState.Normal;
    TrayService? tray;
    Views.FirmwareFlashWindow? firmwareFlashWindow;
    public MainWindow()
    {
        InitializeComponent();DataContext=vm;
        Win32Properties.AddWndProcHookCallback(this, HandleSetupExit);
        if(preview)
        {
            ShowActivated=false;ShowInTaskbar=false;
            // Avalonia can normalize an off-screen startup position back onto a monitor.
            // Move after Show as well, so automated windows never cover the user's work.
            Opened+=(_,_)=>
            {
                if(Environment.GetEnvironmentVariable("UAB_PREVIEW_ALLOW_WINDOWS")!="1")Position=new Avalonia.PixelPoint(-10000,-10000);
            };
        }
        Opened+=(_,_)=>QueueViewportCheck();
        ScalingChanged+=(_,_)=>QueueViewportCheck();
        PositionChanged+=(_,_)=>QueueViewportCheck();
        vm.RequestIpAddressDialog=editor=>new Views.IpAddressDialog(editor).ShowDialog(this);
        vm.RequestManualConnectDialog=editor=>new Views.ManualConnectDialog(editor).ShowDialog(this);
        vm.PendingFrameAsync=WaitForPendingFrameAsync;
        if(!preview)try{tray=new TrayService(this,vm);}catch(Exception error){vm.Log("托盘不可用："+error.Message);}
        vm.RequestExit=ExitAsync;vm.RequestShutdownExit=ShutdownAndExitAsync;vm.RequestHide=()=>{if(tray is not null)Hide();else WindowState=WindowState.Minimized;};
        vm.PropertyChanged+=(_,args)=>{if(args.PropertyName==nameof(MainViewModel.SelectedPage))MainContentScroller.Offset=default;};
        Opened+=async(_,_)=>
        {
            // Opened also fires after Hide/Show; startup policy must never hide a tray restore.
            if(startupHandled)return;
            startupHandled=true;
            bool startInTray=vm.StartInTray||(App.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop&&desktop.Args?.Contains("--tray")==true);
            if(!preview&&!restoringFromTray&&tray is not null&&startInTray)Hide();
            if(!preview||previewAutoAttach)await vm.InitializeAsync();
        };
        PropertyChanged+=(_,args)=>
        {
            if(args.Property!=WindowStateProperty)return;
            if(WindowState!=WindowState.Minimized){restoreWindowState=WindowState;return;}
            if(!restoringFromTray&&vm.MinimizeToTray&&tray is not null)Hide();
        };
        Closing+=async(_,args)=>{if(exiting)return;args.Cancel=true;if(!preview&&tray is not null&&vm.CloseToTray&&!exitInProgress){Hide();return;}await ExitAsync();};
        if(!preview)SingleInstance.WindowReady(ShowFromTray);
    }
    public void ShowFromTray()
    {
        if(exiting)return;
        restoringFromTray=true;
        try
        {
            // Normalize while hidden so Show cannot trigger minimize-to-tray again.
            if(WindowState==WindowState.Minimized)WindowState=restoreWindowState;
            Show();QueueViewportCheck();if(!preview)Activate();
        }
        finally{restoringFromTray=false;}
    }
    async Task WaitForPendingFrameAsync()
    {
        if(!IsVisible||WindowState==WindowState.Minimized)return;
        var rendered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestAnimationFrame(_=>rendered.TrySetResult());
        try{await rendered.Task.WaitAsync(TimeSpan.FromMilliseconds(250));}catch(TimeoutException){}
    }
    public void ShowPage(string page){vm.Navigate(page);ShowFromTray();}
    void FirmwareFlashClicked(object? sender,Avalonia.Interactivity.RoutedEventArgs e)=>ShowFirmwareFlasher();
    void FirmwareUpdateClicked(object? sender,Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (vm.ShowFirmwareUpdate && vm.CanUpgradeConnectedFirmware) ShowFirmwareFlasher(fromDeviceCard: true);
    }
    void DismissFirmwareUpdateClicked(object? sender,Avalonia.Interactivity.RoutedEventArgs e)=>vm.DismissFirmwareUpdate();
    public Views.FirmwareFlashWindow ShowFirmwareFlasher(bool fromDeviceCard = false)
    {
        var usbModel=vm.IsConnected?vm.FirmwareBoardModel:vm.SelectedDevice?.Device.Model;
        if(!vm.IsConnected && usbModel==null)
            usbModel=vm.RememberedBoards.OrderByDescending(row=>row.Board.LastConnected).FirstOrDefault()?.Board.Name;
        var mode = FirmwareWindowMode.General;
        if (fromDeviceCard && vm.IsConnected && usbModel == UsbAudioBridge.FirmwareBoard.Wired.Model)
            mode = UsbAudioBridge.BundledFirmware.NeedsWiredBootstrap(vm.FirmwareVersion)
                ? FirmwareWindowMode.WiredSetup : FirmwareWindowMode.WiredUpgrade;
        // A general-purpose window may already hold a manually selected wireless image.
        if (firmwareFlashWindow is { } existing && existing.ViewModel.Mode != mode && existing.ViewModel.CanClose)
            existing.Close();
        if(firmwareFlashWindow is null)
        {
            firmwareFlashWindow=new Views.FirmwareFlashWindow(new FirmwareFlashViewModel { Mode = mode },usbModel);
            firmwareFlashWindow.Closed+=(_,_)=>firmwareFlashWindow=null;
            firmwareFlashWindow.Show(this);
        }
        else
        {
            if(firmwareFlashWindow.WindowState==WindowState.Minimized)firmwareFlashWindow.WindowState=WindowState.Normal;
            firmwareFlashWindow.Show();if(!preview)firmwareFlashWindow.Activate();
            if(usbModel!=null)_=firmwareFlashWindow.ViewModel.SelectDefaultUsbAsync(usbModel);
        }
        if (firmwareFlashWindow.ViewModel.CanEditLan)
        {
            if(vm.IsConnected && ((!fromDeviceCard && vm.FirmwareBoardModel==UsbAudioBridge.FirmwareBoard.Wired.Model) ||
                !System.Net.IPAddress.TryParse(vm.ConnectedAddress,out _))){
                firmwareFlashWindow.ViewModel.UseManualConnection();
                firmwareFlashWindow.FirmwareModes.SelectedIndex=0;
            }
            else if (vm.IsConnected && vm.CanUpgradeConnectedFirmware && System.Net.IPAddress.TryParse(vm.ConnectedAddress, out _))
            {
                firmwareFlashWindow.FirmwareModes.SelectedIndex = 1;
                _ = firmwareFlashWindow.ViewModel.UseCurrentConnectionAsync(vm);
            }
            else
            {
                firmwareFlashWindow.ViewModel.UseManualConnection();
                if (vm.SelectedDevice is {} selected) firmwareFlashWindow.ViewModel.UseSelectedDevice(selected.Device);
            }
        }
        return firmwareFlashWindow;
    }
    Views.UsbProvisioningWindow? usbProvisioningWindow;
    void UsbProvisioningClicked(object? sender,Avalonia.Interactivity.RoutedEventArgs e)
    {
        if(usbProvisioningWindow is null){usbProvisioningWindow=new();usbProvisioningWindow.Closed+=(_,_)=>usbProvisioningWindow=null;usbProvisioningWindow.Show(this);}
        else{usbProvisioningWindow.Show();usbProvisioningWindow.Activate();}
    }
    public void ShowPage(int index)=>ShowPage(index switch{0=>"虚拟声卡",1=>"播放",2=>"虚拟声卡",3=>"虚拟声卡",4=>"日志",5=>"设置",_=>"主页"});
    public async Task ExitAsync()
    {
        if(exiting||exitInProgress)return;
        if(firmwareFlashWindow?.ViewModel.IsWriting==true){vm.Log("正在传输固件，请等待完成后退出应用。");if(!preview)firmwareFlashWindow.Activate();return;}
        if(usbProvisioningWindow?.IsSaving==true){vm.Log("正在保存 USB 配网，请等待结果查询完成后退出。");usbProvisioningWindow.Activate();return;}
        usbProvisioningWindow?.Close();firmwareFlashWindow?.Close();exitInProgress=true;
        try{await vm.DisposeAsync();tray?.Dispose();tray=null;exiting=true;Close();}
        catch(Exception error){exitInProgress=false;vm.Log("退出未完成："+error.Message);ShowFromTray();}
    }
    // Retained command alias: every user-facing exit uses the same cleanup path.
    public Task ShutdownAndExitAsync() => ExitAsync();
}
