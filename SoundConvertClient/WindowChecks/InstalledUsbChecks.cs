using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SoundConvertClient;
using SoundConvertClient.Views;
using UsbAudioBridge;

internal static partial class Program
{
    sealed class BootstrapDrive : IBootselDriveAccess
    {
        public BootselDrive Target { get; } = new("X:\\", "test-volume", "RP2350", "RP2350");
        public List<MemoryStream> Writes { get; } = [];
        public bool FailOpen { get; set; }
        public Task<IReadOnlyList<BootselDrive>> ScanAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BootselDrive>>([Target]);
        public Task<Stream> OpenFirmwareAsync(BootselDrive target)
        {
            if (target != Target || FailOpen) throw new IOException("Drive disconnected");
            var output = new MemoryStream();
            Writes.Add(output);
            return Task.FromResult<Stream>(output);
        }
    }

    static async Task RunInstalledUsb(MainWindow main,string[] args)
    {
        var wired=FirmwareBoard.Wired;
        var wireless=FirmwareBoard.Wireless;
        static string ImagePath(string root,FirmwareBoard board) => Path.Combine(root,
            BundledFirmware.ReleaseFor(board.Model)[1..],BundledFirmware.UsbFileName(board));
        static async Task Ready(FirmwareFlashViewModel vm){
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while(vm.IsLoading||(!vm.HasFile&&!vm.HasError))await Task.Delay(15,timeout.Token);
        }
        static bool Matched(FirmwareFlashViewModel vm,string path)=>vm.HasFile&&vm.FilePath==path&&
            string.Equals(vm.Sha256,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),StringComparison.OrdinalIgnoreCase);

        string appRoot=Path.Combine(AppContext.BaseDirectory,"Firmware");
        Model(main).Navigate("关于");
        await Task.Delay(120);main.UpdateLayout();
        var about=main.GetVisualDescendants().OfType<AboutPage>().Single();
        Check(about.IsEffectivelyVisible && about.FindControl<TextBlock>("WiredFirmwareVersion")!.Text==BundledFirmware.ReleaseFor(wired.Model)
            && about.FindControl<TextBlock>("WirelessFirmwareVersion")!.Text==BundledFirmware.ReleaseFor(wireless.Model),
            "About shows both bundled firmware versions offline");
        using(var view=new RenderTargetBitmap(new PixelSize((int)main.Bounds.Width,(int)main.Bounds.Height))){
            view.Render(main);view.Save(Path.Combine(output,"about-firmware.png"),new PngBitmapEncoderOptions());
        }
        var window=main.ShowFirmwareFlasher();
        try{
            var vm=window.ViewModel;await Ready(vm);
            Check(Matched(vm,ImagePath(appRoot,wireless))&&!vm.CanFlash,"opening the standalone USB page selects the installed wireless application",vm.FilePath);
            SetField(Model(main),"backendAvailable",true);
            void Snapshot(FirmwareBoard board,string version,bool connected=true,bool connecting=false,bool canUpgrade=true)
            {
                Model(main).ApplySnapshot(new EngineSnapshot(EngineProtocol.Version,EngineProtocol.Release,Environment.ProcessId,
                    new Dictionary<string,JsonElement>{
                        ["IsConnected"]=EngineProtocol.Json(connected),
                        ["IsConnecting"]=EngineProtocol.Json(connecting),
                        ["CanUpgradeConnectedFirmware"]=EngineProtocol.Json(canUpgrade),
                        ["Status"]=EngineProtocol.Json(connected ? $"已连接 · {board.Model}" : "未连接"),
                        ["FirmwareVersion"]=EngineProtocol.Json(version),
                        ["ConnectedAddress"]=EngineProtocol.Json("192.0.2.1"),
                        ["FirmwareBoardModel"]=EngineProtocol.Json(board.Model)
                    },[],[],[],[],[],[],[],[],[],null,null,null,null));
                main.UpdateLayout();
            }
            var banner=main.FindControl<Border>("FirmwareUpdateBanner")!;
            var summary=main.FindControl<TextBlock>("FirmwareUpdateSummary")!;
            var upgrade=main.FindControl<Button>("OpenFirmwareUpdate")!;
            Snapshot(wireless,"V0.13.9",connecting:true);
            Check(!banner.IsVisible,"no update prompt before connection is ready");
            Snapshot(wireless,"V0.13.9",canUpgrade:false);
            Check(banner.IsEffectivelyVisible && !upgrade.IsEffectivelyEnabled && summary.Text!.Contains(wireless.Model)
                && summary.Text.Contains(BundledFirmware.Release),"wireless notice uses its own target and respects management permission");
            main.FindControl<Button>("DismissFirmwareUpdate")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Snapshot(wireless,"V0.13.9");
            Check(!banner.IsVisible,"dismissal survives status refresh");
            Snapshot(wired,"V0.14.1");
            Check(banner.IsVisible,"dismissal does not suppress another board's upgrade");
            Snapshot(wireless,"V0.13.9",connected:false);
            Check(!banner.IsVisible,"no prompt after disconnect");
            Snapshot(wireless,"V0.13.9");
            main.FindControl<Button>("DismissFirmwareUpdate")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Snapshot(wireless,"V0.13.9",connected:false);
            Snapshot(wireless,"V0.13.9");
            Check(banner.IsVisible,"reconnecting an outdated board restores the prompt");
            foreach(var version in new[]{BundledFirmware.Release,"V0.14.10","unknown"}){
                Snapshot(wireless,version);
                Check(!banner.IsVisible,"no upgrade suggestion for "+version);
            }
            Snapshot(wired,"V0.14.1");
            Check(banner.IsEffectivelyVisible && upgrade.IsEffectivelyEnabled && summary.Text!.Contains(wired.Model)
                && summary.Text.Contains("V0.14.1") && summary.Text.Contains(BundledFirmware.WiredRelease),
                "wired notice compares installed and bundled wired versions");
            using(var view=new RenderTargetBitmap(new PixelSize((int)main.Bounds.Width,(int)main.Bounds.Height))){
                view.Render(main);view.Save(Path.Combine(output,"firmware-update-prompt.png"),new PngBitmapEncoderOptions());
            }
            main.ShowFirmwareFlasher();await Ready(vm);
            Check(Matched(vm,ImagePath(appRoot,wired))&&!vm.CanFlash,"a connected wired board selects its own installed UF2",vm.FilePath);
            await vm.LoadFileAsync(ImagePath(appRoot,wireless));main.ShowFirmwareFlasher();
            Check(Matched(vm,ImagePath(appRoot,wireless)),"reopening the existing window preserves a manually selected file");

            Model(main).Navigate("虚拟声卡");
            main.UpdateLayout();
            var card=main.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="ConnectedFirmwareButton");
            Check(card.IsEffectivelyVisible && card.IsEffectivelyEnabled,"wired device card offers firmware upgrade");
            upgrade.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            window=main.OwnedWindows.OfType<FirmwareFlashWindow>().Single();
            vm=window.ViewModel;
            await Ready(vm);await Task.Delay(90);window.UpdateLayout();
            var modes=window.FindControl<TabControl>("FirmwareModes")!;
            Check(modes.SelectedIndex==0 && !((TabItem)modes.Items[1]!).IsVisible && !vm.CanEditLan,
                "upgrade prompt opens USB bootstrap for pre-OTA wired board even with a network address");
            var shortcuts=window.GetVisualDescendants().OfType<Button>()
                .Where(b=>b.IsEffectivelyVisible && b.Command==vm.UseBundledUsbCommand);
            Check(shortcuts.Select(b=>b.CommandParameter).SequenceEqual(["wired-partitions",wired.Model]) &&
                Matched(vm,Path.Combine(Path.GetDirectoryName(ImagePath(appRoot,wired))!,BundledFirmware.UsbFileName(wired,true))) && !vm.CanFlash,
                "wired upgrade replaces an earlier wireless selection and hides wireless shortcuts");
            using var preview=new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height));
            preview.Render(window);preview.Save(Path.Combine(output,"usb-firmware-wired.png"),new PngBitmapEncoderOptions());
            await vm.LoadFileAsync(ImagePath(appRoot,wireless));
            Check(!vm.HasFile && !vm.CanFlash && vm.Error.Contains(wired.Model),"wired upgrade rejects a manually chosen wireless UF2");
            await vm.LoadBundledUsbAsync(wired.Model);
            Check(Matched(vm,ImagePath(appRoot,wired)) && !vm.HasError,"wired shortcut restores the correct image");
            Snapshot(wired,BundledFirmware.WiredRelease);
            Check(!banner.IsVisible,"the prompt disappears when the board reaches the bundled version");
            card.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            window=main.OwnedWindows.OfType<FirmwareFlashWindow>().Single();
            Check(window.FindControl<TabControl>("FirmwareModes")!.SelectedIndex==1 && !window.ViewModel.CanEditLanAddress,
                "current wired device card opens LAN targeting the connected management session");
            window=main.ShowFirmwareFlasher();
            await Ready(window.ViewModel);
            Check(window.ViewModel.CanEditLan && ((TabItem)window.FindControl<TabControl>("FirmwareModes")!.Items[1]!).IsVisible,
                "sidebar reopens the general firmware tools");
            Snapshot(wireless,"V0.13.9");
            upgrade.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(window.FindControl<TabControl>("FirmwareModes")!.SelectedIndex==1 && !window.ViewModel.CanEditLanAddress,
                "wireless upgrade prompt opens LAN for the connected board");
        }finally{SetField(Model(main),"backendAvailable",false);window.Close();}

        int arg=Array.IndexOf(args,"--usb-installed")+1;
        string root=arg<args.Length?Path.GetFullPath(args[arg]):appRoot;
        var usb=new FirmwareFlashWindow(new FirmwareFlashViewModel(firmwareDirectory:root));
        usb.Show(main);
        try{
            var vm=usb.ViewModel;await Ready(vm);await Task.Delay(90);usb.UpdateLayout();
            Check(Matched(vm,ImagePath(root,wireless))&&usb.FindControl<TextBox>("FirmwareFilePath")!.Text==vm.FilePath,
                "opening the USB tab displays the validated disk path",vm.FilePath);
            using var bitmap=new RenderTargetBitmap(new PixelSize((int)usb.Bounds.Width,(int)usb.Bounds.Height));
            bitmap.Render(usb);bitmap.Save(Path.Combine(output,"usb-firmware-default.png"),new PngBitmapEncoderOptions());
            await vm.LoadBundledUsbAsync(wired.Model);
            Check(Matched(vm,ImagePath(root,wired))&&!vm.CanFlash,"wired shortcut reads the wired disk file");
            await vm.LoadBundledUsbAsync("partitions");
            Check(vm.HasFile&&vm.FilePath.EndsWith("-partitions.uf2")&&!vm.CanFlash,"partition table is an explicit choice");
        }finally{usb.Close();}

        string application = ImagePath(root, wired);
        string table = Path.Combine(Path.GetDirectoryName(application)!, BundledFirmware.UsbFileName(wired, true));
        var drive = new BootstrapDrive();
        using (var setup = new FirmwareFlashViewModel(drive, root) { Mode = FirmwareWindowMode.WiredSetup })
        {
            await setup.SelectDefaultUsbAsync(wired.Model);
            await setup.RefreshAsync();
            Check(Matched(setup, table) && setup.FlashAction.StartsWith("1/2"), "bootstrap begins with the partition table");
            setup.SelectedDrive = drive.Target;
            setup.BoardConfirmed = true;
            drive.FailOpen = true;
            await setup.FlashAsync();
            Check(setup.HasError && Matched(setup, table) && !setup.CanFlash && drive.Writes.Count == 0,
                "a failed partition write never advances to the application");
            drive.FailOpen = false;
            setup.SelectedDrive = drive.Target;
            setup.BoardConfirmed = true;
            await setup.FlashAsync();
            await setup.SelectDefaultUsbAsync(wired.Model);
            Check(drive.Writes.Count == 1 && drive.Writes[0].ToArray().SequenceEqual(File.ReadAllBytes(table)) &&
                Matched(setup, application) && setup.Progress == 0 && setup.FlashAction.StartsWith("2/2") &&
                setup.SelectedDrive == null && !setup.BoardConfirmed && !setup.CanFlash,
                "partition transfer stages the application and clears the previous drive and consent");
            setup.SelectedDrive = drive.Target;
            await setup.FlashAsync();
            Check(drive.Writes.Count == 1 && !setup.CanFlash, "even the same volume requires fresh confirmation");
            setup.BoardConfirmed = true;
            await setup.FlashAsync();
            Check(drive.Writes.Count == 2 && drive.Writes[1].ToArray().SequenceEqual(File.ReadAllBytes(application)) &&
                setup.Progress == 100 && !setup.CanFlash && !setup.HasError, "the second transfer writes the application");
        }

        string versions=Path.Combine(output,"version-fixture-"+Guid.NewGuid().ToString("N"));
        string pair = Directory.CreateDirectory(Path.Combine(versions, BundledFirmware.WiredRelease[1..])).FullName;
        File.Copy(table, Path.Combine(pair, Path.GetFileName(table)));
        using (var incomplete = new FirmwareFlashViewModel(drive, versions))
        {
            await incomplete.LoadBundledUsbAsync("wired-partitions");
            Check(incomplete.HasError && !incomplete.HasFile && !incomplete.CanFlash,
                "missing companion application blocks the destructive first step");
            string path = Path.Combine(pair, Path.GetFileName(application));
            File.Copy(application, path);
            File.WriteAllText(path + ".manifest.json", "{}");
            await incomplete.LoadBundledUsbAsync("wired-partitions");
            Check(incomplete.HasError && !incomplete.HasFile && !incomplete.CanFlash,
                "a bad companion manifest blocks partition installation");
            File.Copy(application + ".manifest.json", path + ".manifest.json", true);
            await incomplete.LoadFileAsync(Path.Combine(pair, Path.GetFileName(table)));
            Check(incomplete.HasFile && incomplete.FlashAction.StartsWith("1/2") && !incomplete.CanFlash,
                "a manually selected wired table in the general window uses the same two steps");
        }
        string original=ImagePath(root,wireless);
        string Copy(string version,bool manifest){
            string folder=Directory.CreateDirectory(Path.Combine(versions,version)).FullName;
            string path=Path.Combine(folder,Path.GetFileName(original));File.Copy(original,path);
            if(manifest)File.Copy(original+".manifest.json",path+".manifest.json");
            return path;
        }
        var latest=Copy("0.14.10",true);var old=Copy("0.14.9",true);
        File.SetLastWriteTimeUtc(old,DateTime.UtcNow.AddDays(2));
        using var fixture=new FirmwareFlashViewModel(firmwareDirectory:versions);
        await fixture.SelectDefaultUsbAsync(wireless.Model);
        Check(Matched(fixture,latest),"latest is determined by numeric version, independent of file timestamp");
        string bad=Copy("0.14.11",false);
        await fixture.LoadBundledUsbAsync(wireless.Model);
        Check(!fixture.HasFile&&fixture.HasError&&fixture.FilePath==bad&&!fixture.CanFlash,"invalid latest image is not armed and shows its validation error");
        File.Copy(original+".manifest.json",bad+".manifest.json");
        File.Copy(original,Path.Combine(versions,"0.14.11",BundledFirmware.UsbFileName(wired)));
        File.Copy(original+".manifest.json",Path.Combine(versions,"0.14.11",BundledFirmware.UsbFileName(wired)+".manifest.json"));
        await fixture.LoadBundledUsbAsync(wired.Model);
        Check(!fixture.HasFile&&fixture.HasError&&!fixture.CanFlash,"board identity is verified even if a file was renamed");
    }
}
