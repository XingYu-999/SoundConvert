using System.Reflection;
namespace UsbAudioBridge;

public enum FirmwareCompatibility { Current, Older, Newer, Unknown }

public static class BundledFirmware
{
    public const string WiredPackage = "builtin:SoundConvertBoard.scfw";
    public static string PackageFor(string model) => model == FirmwareBoard.Wired.Model ? WiredPackage :
        model == FirmwareBoard.Wireless.Model ? WirelessPackage : throw new InvalidDataException("没有适用于该板型的内置升级包。");
    public const string WirelessPackage = "builtin:SoundConvertBoardWireless.scfw";
    static Version BuildVersion(string key)=>Version.Parse(typeof(BundledFirmware).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(x=>x.Key==key).Value!);
    public static Version Supported { get; } = BuildVersion("FirmwareVersion");
    public static Version WiredSupported {get;}=BuildVersion("WiredFirmwareVersion");
    public static string WiredRelease => "V"+WiredSupported;
    public static bool NeedsWiredBootstrap(string? version) =>
        !TryVersion(version, out var running) || running < new Version(0, 14, 2);
    public static string Release => "V"+Supported;
    public static string ReleaseFor(string model)=>model==FirmwareBoard.Wired.Model?WiredRelease:
        model==FirmwareBoard.Wireless.Model?Release:"未知板型";
    public static bool TryVersion(string? value, out Version version)
    {
        version = new Version(0,0);
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text=value.Trim();
        if(text.StartsWith('v')||text.StartsWith('V'))text=text[1..];
        if(!Version.TryParse(text,out var parsed)||parsed.Build<0||parsed.Revision>=0)return false;
        version=parsed;return true;
    }
    public static FirmwareCompatibility Classify(string model,string? installed)
    {
        if((model!=FirmwareBoard.Wireless.Model && model!=FirmwareBoard.Wired.Model)||!TryVersion(installed,out var version))
            return FirmwareCompatibility.Unknown;
        var target=model==FirmwareBoard.Wired.Model?WiredSupported:Supported;
        return version<target?FirmwareCompatibility.Older:version>target?FirmwareCompatibility.Newer:FirmwareCompatibility.Current;
    }
    public static void RequireCompatible(string model,string? installed)
    {
        if(Classify(model,installed)!=FirmwareCompatibility.Current)
            throw new InvalidOperationException($"板型 {model}，固件 {installed??"未知"}。请先通过固件维护恢复配套版本 {ReleaseFor(model)}。");
    }
    internal static Stream Open(string name) => typeof(BundledFirmware).Assembly.GetManifestResourceStream("Firmware."+name)
        ?? throw new FileNotFoundException($"安装包缺少内置固件 {name}。");
    public static string UsbFileName(FirmwareBoard board,bool partitions=false)
    {
        if(board==FirmwareBoard.Wireless)return partitions?"SoundConvertBoardWireless-partitions.uf2":"SoundConvertBoardWireless.uf2";
        if(board==FirmwareBoard.Wired)return partitions?"SoundConvertBoard-partitions.uf2":"SoundConvertBoard.uf2";
        throw new ArgumentException("没有此板型的 USB 固件。",nameof(board));
    }
    public static async Task<FirmwareUf2> UsbAsync(FirmwareBoard board,bool partitions=false,CancellationToken ct=default)
    {
        string name=UsbFileName(board,partitions);
        using var input=Open(name);using var bytes=new MemoryStream();
        await input.CopyToAsync(bytes,ct);
        var image=FirmwareUf2.Parse(bytes.ToArray(),name);
        if(image.Board!=board || image.IsPartitionTable!=partitions)throw new InvalidDataException("内置 USB 固件板型或分区布局不匹配。");
        if(!partitions){
            using var manifest=Open(name+".manifest.json");await image.CheckManifestAsync(manifest,ct);
        }
        return image;
    }
}
