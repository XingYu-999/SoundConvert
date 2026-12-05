using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using SoundConvertClient;
using SoundConvertClient.Views;
using UsbAudioBridge;

internal static partial class Program
{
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
        var window=main.ShowFirmwareFlasher();
        try{
            var vm=window.ViewModel;await Ready(vm);
            Check(Matched(vm,ImagePath(appRoot,wireless))&&!vm.CanFlash,"opening the standalone USB page selects the installed wireless application",vm.FilePath);
            var values=(Dictionary<string,JsonElement>)Field(Model(main),"values");
            SetField(Model(main),"backendAvailable",true);
            values["IsConnected"]=EngineProtocol.Json(true);
            values["FirmwareBoardModel"]=EngineProtocol.Json(wired.Model);
            main.ShowFirmwareFlasher();await Ready(vm);
            Check(Matched(vm,ImagePath(appRoot,wired))&&!vm.CanFlash,"a connected wired board selects its own installed UF2",vm.FilePath);
            await vm.LoadFileAsync(ImagePath(appRoot,wireless));main.ShowFirmwareFlasher();
            Check(Matched(vm,ImagePath(appRoot,wireless)),"reopening the existing window preserves a manually selected file");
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

        string versions=Path.Combine(output,"version-fixture-"+Guid.NewGuid().ToString("N"));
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
