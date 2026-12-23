using System.Text.Json;
using UsbAudioBridge;

namespace SoundConvertClient;

public sealed record ConnectedFirmwareResult(LanFirmwareTarget Target, string? RestoreNotice = null);

public sealed partial class BridgeRuntime
{
    public string FirmwareBoardModel { get; private set; }="";
    public bool FirmwareMaintenanceOnly=>IsConnected && control?.FirmwareMaintenanceOnly==true;
    public string FirmwareCompatibilityHint {get; private set;}="";
    void SetFirmwareCompatibility(FirmwareCompatibility state){
        FirmwareCompatibilityHint=state switch {
            FirmwareCompatibility.Older when FirmwareBoardModel==FirmwareBoard.Wired.Model && BundledFirmware.NeedsWiredBootstrap(FirmwareVersion)
                => $"有线板 {FirmwareVersion} 尚不支持局域网升级。请点击「固件升级」，通过 USB 安装有线板分区表和 {BundledFirmware.WiredRelease} 固件。",
            FirmwareCompatibility.Older=>$"固件 {FirmwareVersion} 低于配套版本 {BundledFirmware.ReleaseFor(FirmwareBoardModel)}。请刷写内置固件后使用。",
            FirmwareCompatibility.Newer=>$"固件 {FirmwareVersion} 高于本软件支持的最高版本 {BundledFirmware.ReleaseFor(FirmwareBoardModel)}。请更新桌面端，或恢复内置版本。",
            FirmwareCompatibility.Unknown=>"无法识别板型或固件版本。请核对设备并使用固件烧写。",
            _=>""
        };
        Changed(nameof(FirmwareCompatibilityHint));Changed(nameof(FirmwareMaintenanceOnly));Changed(nameof(FirmwareBoardModel));Changed(nameof(CanUpgradeConnectedFirmware));
    }
    public bool CanUpgradeConnectedFirmware => IsConnected && !IsBusy &&
        (control?.IsOwner==true || (FirmwareBoardModel==FirmwareBoard.Wired.Model && BundledFirmware.NeedsWiredBootstrap(FirmwareVersion)));
    public int FirmwareTransferPercent { get; private set; }

    internal async Task<string> ConnectedFirmwareAsync(string operation, JsonElement args, CancellationToken ct)
    {
        var session = Session;
        if (!IsConnected || !session.IsOwner || session.NetworkPort == 0 ||
            session.DeviceId != args.GetProperty("identity").GetString())
            throw new InvalidOperationException("管理连接已改变，请重新选择已连接的网络板卡。");
        var current = await LanFirmwareUpdate.InspectAsync(session, session.NetworkPort, session.NetworkInterfaceAddress, ct);
        if (operation == "inspect") return JsonSerializer.Serialize(new ConnectedFirmwareResult(current));
        if (operation != "install") throw new ArgumentException("未知的固件操作。");
        if (current != args.GetProperty("target").Deserialize<LanFirmwareTarget>())
            throw new InvalidOperationException("板卡已重新启动或连接路径已改变，请重新检查设备。");
        var package = await LanFirmwarePackage.LoadAsync(args.GetProperty("path").GetString()!, ct);
        if (package.FileDigest != args.GetProperty("digest").GetString() || package.Board.Model != current.Model)
            throw new InvalidDataException("文件或板型已改变，请重新选择升级包。");
        if (!string.IsNullOrEmpty(PendingTransaction)) throw new InvalidOperationException("请先完成当前配置事务。");

        bool playback = FirmwareMaintenanceOnly || (listeningIntent && receiver != null), microphone = IsMicrophoneSending;
        FirmwareTransferPercent = 0;
        var progress = new Progress<int>(value => FirmwareTransferPercent = value);
        LanFirmwareTarget running;
        string? restoreNotice = null;
        try {
            await StopMicrophone();
            await StopListening();
            await LanFirmwareUpdate.UploadAsync(session, package, current, progress, ct,args.TryGetProperty("restoreOlder",out var restore)&&restore.ValueKind==JsonValueKind.True);
            await DisconnectCore(cancelAutoConnect: true);
            running = await LanFirmwareUpdate.WaitForBootAsync(package, current, progress, ct);
        } finally {
            try {
                // Closing the owner also releases an incomplete transfer immediately.
                if (ReferenceEquals(control, session)) await DisconnectCore(cancelAutoConnect: true);
                if (!IsConnected && !ct.IsCancellationRequested && !shuttingDown &&
                    SelectedSearchAdapter?.Address == current.LocalAddress) {
                    Address = current.Address; ControlPort = current.Port;
                    await ConnectCore(current.DeviceId, startListening: false, announce: false, cancellationToken: ct, recovering: true);
                }
                if (IsConnected && CanManage && Session.DeviceId == current.DeviceId) {
                    if (playback && UsbState=="RUNNING") await Listen();
                    if (microphone) await StartMicrophone();
                }
                else restoreNotice = FirmwareMaintenanceOnly ? FirmwareCompatibilityHint : "管理连接尚未恢复，可在设备页重新连接。";
            } catch (Exception error) { restoreNotice = "恢复管理连接或音频时出错：" + error.Message; }
            if (restoreNotice != null) Log(restoreNotice);
        }
        return JsonSerializer.Serialize(new ConnectedFirmwareResult(running, restoreNotice));
    }
}
