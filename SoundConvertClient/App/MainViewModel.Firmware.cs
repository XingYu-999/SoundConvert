using System.ComponentModel;
using System.Text.Json;
using UsbAudioBridge;

namespace SoundConvertClient;

public sealed partial class MainViewModel
{
    public bool FirmwareMaintenanceOnly=>Get<bool>(nameof(FirmwareMaintenanceOnly));
    public string FirmwareBoardModel=>Get<string>(nameof(FirmwareBoardModel))??"";
    public string FirmwareCompatibilityHint=>Get<string>(nameof(FirmwareCompatibilityHint))??"";
    public bool CanUpgradeConnectedFirmware => Get<bool>(nameof(CanUpgradeConnectedFirmware));
    public int FirmwareTransferPercent => Get<int>(nameof(FirmwareTransferPercent));

    bool firmwareUpdateDismissed;
    public bool ShowFirmwareUpdate => IsConnectionReady && !firmwareUpdateDismissed &&
        BundledFirmware.Classify(FirmwareBoardModel, FirmwareVersion) == FirmwareCompatibility.Older;
    public string FirmwareUpdateSummary =>
        $"{FirmwareBoardModel}　当前版本 {FirmwareVersion}　→　内置版本 {BundledFirmware.ReleaseFor(FirmwareBoardModel)}";

    public void DismissFirmwareUpdate()
    {
        firmwareUpdateDismissed = true;
        Changed(nameof(ShowFirmwareUpdate));
    }

    void RefreshFirmwareUpdate(string name)
    {
        if (name != nameof(IsConnecting)) firmwareUpdateDismissed = false;
        Changed(nameof(FirmwareUpdateSummary));
        Changed(nameof(ShowFirmwareUpdate));
    }

    internal async Task<LanFirmwareTarget> InspectFirmwareAsync(string identity)
        => (await FirmwareOperationAsync("inspect", new { identity })).Target;

    internal async Task<ConnectedFirmwareResult> InstallFirmwareAsync(LanFirmwareTarget target, string path, string digest,
        IProgress<int> progress,bool restoreOlder=false)
    {
        void ChangedProgress(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FirmwareTransferPercent)) progress.Report(FirmwareTransferPercent);
        }
        PropertyChanged += ChangedProgress;
        try { return await FirmwareOperationAsync("install", new { identity = target.DeviceId, target, path, digest, restoreOlder }); }
        finally { PropertyChanged -= ChangedProgress; }
    }

    async Task<ConnectedFirmwareResult> FirmwareOperationAsync(string name, object args)
    {
        var response = await SendAsync(new("firmware", name, EngineProtocol.Json(args)));
        if (!response.Ok) throw new InvalidOperationException(response.Error ?? "开发板固件操作失败。");
        return JsonSerializer.Deserialize<ConnectedFirmwareResult>(response.Result ?? "") ?? throw new InvalidDataException("后台未返回设备状态。");
    }
}
