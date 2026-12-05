using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SoundConvertClient;
using SoundConvertClient.Views;
using UsbAudioBridge;

internal static partial class Program
{
    static async Task RunPhysicalFirmware(MainWindow main, string[] args)
    {
        string local = args[2], address = args[3], identity = args[4], path = Path.GetFullPath(args[5]);
        var package = await LanFirmwarePackage.LoadAsync(path);
        var before = await LanFirmwareUpdate.ProbeAsync(address, 49161, localAddress: local);
        if (before.DeviceId != identity || before.Model != package.Board.Model) throw new IOException("Physical target mismatch");
        Check(true,"verified network device before transfer",JsonSerializer.Serialize(before));
        var vm = Model(main);
        async Task Wait(Func<bool> done, string step, int seconds=25) {
            var timer = Stopwatch.StartNew();
            while (!done() && timer.Elapsed.TotalSeconds < seconds) await Task.Delay(100);
            if (!done()) throw new TimeoutException(step + " " + vm.GlobalError);
        }
        await vm.InitializeAsync();
        await Wait(()=>vm.EngineProcessId > 0 && !vm.IsBusy && vm.SearchAdapters.Any(a=>a.Address==local) &&
            vm.LogEntries.Any(entry=>entry.Message.Contains("请搜索设备或手动连接")),"engine startup");
        var adapter = vm.SearchAdapters.Single(a=>a.Address==local);
        var client = (EngineClient)Field(vm,"client");
        var response = await client.RequestAsync(new("connect",Value:EngineProtocol.Json(
            new ConnectRequest(Guid.NewGuid().ToString("N"),address,49161,EngineProtocol.AdapterKey(adapter),identity))));
        if (!response.Ok) throw new IOException(response.Error);
        await Wait(()=>vm.CanUpgradeConnectedFirmware && vm.DeviceIdentity==identity,"connected management session");
        vm.Navigate("虚拟声卡");
        await Wait(()=>main.GetVisualDescendants().OfType<Button>().Any(b=>b.Name=="ConnectedFirmwareButton" && b.IsEffectivelyEnabled),"device card");
        var button=main.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="ConnectedFirmwareButton");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var window=main.OwnedWindows.OfType<FirmwareFlashWindow>().Single();
        var flash=window.ViewModel;
        await Wait(()=>flash.CanEditLan,"automatic inspection");
        if (!flash.LanDeviceSummary.Contains(identity)) throw new IOException(flash.LanStatus);
        Check(window.FindControl<TabControl>("FirmwareModes")!.SelectedIndex==1 && !flash.CanEditLanAddress,
            "connected card opened a locked, identity-verified LAN target",flash.LanDeviceSummary);
        flash.RequestLanFile=()=>Task.FromResult<string?>(path);
        flash.ChooseLanCommand.Execute(null);
        await Wait(()=>flash.CanEditLan,"file validation");
        if(!flash.CanUpdateLan) throw new IOException(flash.LanStatus);
        flash.UpdateLanCommand.Execute(null);
        await Wait(()=>!flash.IsWriting,"physical firmware transfer",180);
        if(flash.LanProgress!=100) throw new IOException(flash.LanStatus);
        await Wait(()=>vm.IsConnected && vm.CanManage && vm.DeviceIdentity==identity,"restored management session");
        var after=await LanFirmwareUpdate.ProbeAsync(address,49161,localAddress:local);
        Check(after.DeviceId==identity && after.Boot!=before.Boot && after.Slot==1-before.Slot &&
            after.Version==package.Version,"board rebooted into verified target partition",JsonSerializer.Serialize(after));
        Check(vm.ConnectedAddress==address && vm.CanManage,"management ownership restored",flash.LanStatus);
        window.Close();
    }
}
