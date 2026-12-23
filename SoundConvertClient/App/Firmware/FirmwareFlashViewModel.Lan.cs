using UsbAudioBridge;

namespace SoundConvertClient;

public sealed partial class FirmwareFlashViewModel
{
    LanFirmwareTarget? lanTarget;
    LanFirmwarePackage? lanPackage;
    Device? selectedNetworkDevice;
    MainViewModel? connectedClient;
    string? connectedIdentity;
    public bool CanEditLanAddress => CanEditLan && connectedClient == null;
    string lanAddress = "", lanFile = "", lanStatus = "请输入板卡地址并检查设备。";
    bool lanBusy;
    int lanProgress;
    public Func<Task<string?>>? RequestLanFile { get; set; }
    public UiCommand ProbeLanCommand { get; }
    public UiCommand ChooseLanCommand { get; }
    public UiCommand UpdateLanCommand { get; }
    public bool CanEditLan => !RequiresWiredSetup && !lanBusy && !writing && !disposed;
    bool LanRollback => lanPackage!=null && lanTarget!=null && LanFirmwareUpdate.IsRollback(lanPackage,lanTarget);
    string? LanModel => lanTarget?.Model ?? connectedClient?.FirmwareBoardModel ?? selectedNetworkDevice?.Model;
    public string BundledLabel => LanModel is { } model
        ? $"使用内置固件 {BundledFirmware.ReleaseFor(model)}" : "检查设备后匹配内置固件";
    public bool HasLanPackageNotice => LanPackageNotice.Length!=0;
    public string LanPackageNotice => lanPackage is {} p && p.Version!=BundledFirmware.ReleaseFor(p.Board.Model)
        ? $"所选包为 {p.Version}。写入后本软件仅开放固件维护，正常使用需要 {BundledFirmware.ReleaseFor(p.Board.Model)}。" : "";
    public string LanAction => lanPackage==null||lanTarget==null?"写入并重启":
        LanRollback?$"回退到 {lanPackage.Version} 并重启":lanTarget.Version==lanPackage.Version?
        $"重新写入 {lanPackage.Version} 并重启":$"升级到 {lanPackage.Version} 并重启";
    public UiCommand UseBundledLanCommand {get;}
    public bool CanUpdateLan => CanEditLan && lanPackage != null && lanTarget != null && lanTarget.Model == lanPackage.Board.Model &&
        (!LanRollback||lanTarget.SignedRestore);
    public int LanProgress => lanProgress;
    public string LanStatus => lanStatus;
    public string LanDeviceSummary => lanTarget is null ? "" :
        $"{lanTarget.Model} · {lanTarget.Version} · 分区 {(lanTarget.Slot == 0 ? "A" : "B")} · 设备 {lanTarget.DeviceId}";
    public string LanFileSummary => lanPackage is null ? "尚未选择升级包" :
        $"{(lanFile is BundledFirmware.WirelessPackage or BundledFirmware.WiredPackage ?"软件内置签名包":Path.GetFileName(lanFile))} · {lanPackage.Board.Model} · {lanPackage.Version} · {lanPackage.Length:N0} 字节";
    public string LanAddress {
        get => lanAddress;
        set {
            if (lanAddress == value) return;
            lanAddress = value; lanTarget = null; selectedNetworkDevice = null; lanProgress = 0;
            lanStatus = "请检查此地址上的设备。";
            Changed(); RefreshLanState();
        }
    }
    public void UseSelectedDevice(Device device)
    {
        if (!System.Net.IPAddress.TryParse(device.Address, out _)) return;
        LanAddress = device.Address;
        selectedNetworkDevice = device;
        Changed(nameof(BundledLabel));
    }

    public async Task UseCurrentConnectionAsync(MainViewModel client)
    {
        if (!CanEditLan) return;
        LanAddress = client.ConnectedAddress;
        selectedNetworkDevice = null;
        connectedClient = client;
        connectedIdentity = client.DeviceIdentity;
        await ProbeLanAsync();
    }

    public void UseManualConnection()
    {
        if (!CanEditLan || connectedClient == null) return;
        connectedClient = null; connectedIdentity = null; lanTarget = null;
        lanStatus = "请检查目标板卡。"; RefreshLanState();
    }

    async Task ProbeLanAsync()
    {
        if (!CanEditLan) return;
        lanBusy = true; lanTarget = null; lanProgress = 0; lanStatus = "正在读取设备身份和启动分区…"; RefreshLanState();
        try {
            var found = connectedClient != null
                ? await connectedClient.InspectFirmwareAsync(connectedIdentity!)
                : await LanFirmwareUpdate.ProbeAsync(lanAddress.Trim(), selectedNetworkDevice?.ControlPort ?? 49161,
                    lifetime.Token, selectedNetworkDevice?.LocalAddress);
            if (selectedNetworkDevice is {} device && !StringComparer.OrdinalIgnoreCase.Equals(device.DeviceId, found.DeviceId))
                throw new InvalidOperationException("该地址上的板卡与设备页所选设备不同，请重新搜索。");
            if (IsWiredUpgrade && found.Model != FirmwareBoard.Wired.Model)
                throw new InvalidOperationException("当前连接的板型已改变，请重新打开固件升级。");
            lanTarget = found;
            if(lanPackage==null || lanFile is BundledFirmware.WirelessPackage or BundledFirmware.WiredPackage)
                await SelectBundledLanAsync();
            lanStatus = "已读取设备信息，请核对目标和升级包。";
        } catch (Exception ex) { lanStatus = ex.Message; }
        finally { lanBusy = false; RefreshLanState(); }
    }

    async Task ChooseLanAsync()
    {
        if (!CanEditLan || RequestLanFile is null) return;
        lanBusy = true; RefreshLanState();
        try {
            if (await RequestLanFile() is not {} path) return;
            lanPackage = null; lanProgress = 0;
            lanPackage = await LanFirmwarePackage.LoadAsync(path, lifetime.Token);
            lanFile = path; lanStatus = lanTarget is null ? "升级包校验通过，请检查目标板卡。" : "升级包校验通过，请核对板型和版本后开始升级。";
        } catch (Exception ex) { lanStatus = ex.Message; }
        finally { lanBusy = false; RefreshLanState(); }
    }

    async Task SelectBundledLanAsync()
    {
        lanPackage=null;
        lanFile=BundledFirmware.PackageFor(lanTarget?.Model ?? throw new InvalidOperationException("请先检查设备。"));
        lanPackage=await LanFirmwarePackage.LoadAsync(lanFile,lifetime.Token);
        lanProgress=0;
    }
    async Task UseBundledLanAsync()
    {
        if(!CanEditLan || lanTarget==null)return;
        lanBusy=true;RefreshLanState();
        try{await SelectBundledLanAsync();lanStatus="已选软件内置签名包。";}
        catch(Exception e){lanStatus=e.Message;}
        finally{lanBusy=false;RefreshLanState();}
    }

    async Task UpdateLanAsync()
    {
        if (!CanUpdateLan || lanTarget is not {} target || lanPackage is not {} package) return;
        writing = true; lanProgress = 0; lanStatus = "正在向备用分区传输…"; RefreshState();
        var reporter = new Progress<int>(value => {
            if (!writing) return;
            lanProgress = value;
            if (value == 99) lanStatus = "已提交升级，等待板卡重启并重新接入局域网…";
            Changed(nameof(LanProgress)); Changed(nameof(LanStatus));
        });
        try {
            string? restoreNotice = null;
            if (connectedClient == null)
                lanTarget = await LanFirmwareUpdate.TransferAsync(package, target, reporter, lifetime.Token,LanRollback);
            else
                (lanTarget, restoreNotice) = await connectedClient.InstallFirmwareAsync(target, lanFile, package.FileDigest, reporter,LanRollback);
            lanProgress = 100;
            lanStatus = $"升级完成，已确认设备运行 {lanTarget.Version}，当前分区 {(lanTarget.Slot == 0 ? "A" : "B")}。";
            if (connectedClient != null) lanStatus += restoreNotice ?? "管理连接已恢复。";
        } catch (Exception ex) { lanTarget = null; lanStatus = ex.Message; }
        finally { writing = false; RefreshState(); }
    }

    void RefreshLanState()
    {
        if (lanTarget != null && lanPackage != null && lanTarget.Model != lanPackage.Board.Model)
            lanStatus = $"目标为 {lanTarget.Model}，所选升级包适用于 {lanPackage.Board.Model}。";
        else if(lanTarget!=null && LanRollback && !lanTarget.SignedRestore)
            lanStatus="当前板端未提供签名回退协议。请使用 USB 烧写页选择对应板型的内置 UF2 并通过 BOOTSEL 恢复。";
        foreach (string property in new[] { nameof(BundledLabel), nameof(CanEditLan), nameof(CanEditLanAddress), nameof(CanUpdateLan), nameof(LanProgress),
            nameof(LanStatus), nameof(LanDeviceSummary), nameof(LanFileSummary), nameof(LanAction), nameof(LanPackageNotice), nameof(HasLanPackageNotice) }) Changed(property);
        ProbeLanCommand.Refresh(); ChooseLanCommand.Refresh(); UseBundledLanCommand.Refresh(); UpdateLanCommand.Refresh();
    }
}
