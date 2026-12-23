using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using UsbAudioBridge;

namespace SoundConvertClient;

public enum FirmwareWindowMode { General, WiredSetup, WiredUpgrade }

public sealed partial class FirmwareFlashViewModel : INotifyPropertyChanged, IDisposable
{
    readonly IBootselDriveAccess access;
    readonly string firmwareDirectory;
    string defaultUsbModel=FirmwareBoard.Wireless.Model;
    bool explicitUsbSelection;
    readonly CancellationTokenSource lifetime = new();
    FirmwareUf2? image;
    (string Path, FirmwareUf2 Image)? wiredApplication;
    BootselDrive? selectedDrive;
    bool loading, refreshing, writing, disposed, boardConfirmed;
    string status = "请选择 UF2 固件，并按说明将板卡接入 BOOTSEL 模式。", error = "", filePath = "", log = "";
    int progress, transferGeneration;
    public event PropertyChangedEventHandler? PropertyChanged;
    public Func<Task<string?>>? RequestFile { get; set; }
    public ObservableCollection<BootselDrive> Drives { get; } = [];
    public UiCommand ChooseFileCommand { get; }
    public UiCommand UseBundledUsbCommand {get;}
    public UiCommand RefreshCommand { get; }
    public UiCommand FlashCommand { get; }
    public FirmwareWindowMode Mode { get; init; }
    public bool IsWiredUpgrade => Mode != FirmwareWindowMode.General;
    public bool RequiresWiredSetup => Mode == FirmwareWindowMode.WiredSetup;
    public string WindowTitle => IsWiredUpgrade ? "有线板固件升级" : "固件烧写与局域网升级";
    public string UsbBoardHint => IsWiredUpgrade || image?.Board == FirmwareBoard.Wired
        ? "有线板首次安装需要写入分区表和应用。若已写入分区表，启动盘再次出现时直接烧写「最新有线板固件」。"
        : "W5500-EVB-Pico2 有线板 / RP2350B-Plus-W 无线板";
    public string FlashAction => wiredApplication == null ? "开始烧写" :
        image?.IsPartitionTable == true ? "1/2 写入分区表" : "2/2 写入应用固件";
    public BootselDrive? SelectedDrive
    {
        get => selectedDrive;
        set
        {
            if (selectedDrive == value) return;
            selectedDrive = value;
            BoardConfirmed = false;
            Changed(); RefreshState();
        }
    }
    public bool BoardConfirmed
    {
        get => boardConfirmed;
        set
        {
            if (boardConfirmed == value) return;
            boardConfirmed = value;
            Changed(); RefreshState();
        }
    }
    public string BoardConfirmationText => image?.IsPartitionTable == true
        ? $"我已核对 {image.Board.Model} 实物型号，确认写入首次安装分区表"
        : $"我已核对实物，所选启动盘对应 {image?.Board.Model} 板卡";
    public bool IsWriting => writing;
    public bool IsLoading => loading;
    public bool IsRefreshing => refreshing;
    public bool CanClose => !writing;
    public bool CanChoose => !writing && !loading && !disposed;
    public bool CanRefresh => !writing && !refreshing && !disposed;
    public bool CanSelectDrive => !writing && !disposed;
    public bool CanConfirmBoard => !writing && !loading && !disposed && image is not null && SelectedDrive is not null;
    public bool CanFlash => CanConfirmBoard && BoardConfirmed;
    public bool HasFile => image is not null;
    public bool HasError => error.Length != 0;
    public string Error => error;
    public string Status => status;
    public string FilePath => filePath;
    public string FileSummary => image is null ? "尚未选择有效固件" :
        image.IsPartitionTable ? $"{image.Board.Model} 首次安装用分区表。写入后须再次进入 BOOTSEL 安装对应的应用固件。" :
        $"{image.Board.Model} · {image.Board.FlashMiB} MiB Flash · {image.FileName} · {image.FileBytes:N0} 字节";
    public string FileDetails => image is null ? "" : $"Flash：0x{FirmwareUf2.FlashStart:X8}–0x{image.AddressEnd - 1:X8}\n有效固件：{image.PayloadBytes:N0} 字节；末尾 {image.Board.ReservedKiB} KiB 保留区不在写入范围内。";
    public string Sha256 => image?.Sha256 ?? "";
    public string DriveSummary => Drives.Count == 0 ? "未发现 RP2350 启动盘。请使用 USB 数据线，按住 BOOTSEL 接入本电脑后刷新。" : $"发现 {Drives.Count} 个 RP2350 启动盘，请选择要烧写的板卡。";
    public int Progress => progress;
    public string Log => log;

    public FirmwareFlashViewModel(IBootselDriveAccess? access = null,string? firmwareDirectory=null)
    {
        this.access = access ?? new WindowsBootselDrives();
        this.firmwareDirectory=Path.GetFullPath(firmwareDirectory??Path.Combine(AppContext.BaseDirectory,"Firmware"));
        ChooseFileCommand = new(async _ => { if (RequestFile is not null) { try { if (await RequestFile() is { } path) await LoadFileAsync(path); } catch (Exception e) { Fail("选择文件失败", e); } } }, () => CanChoose);
        RefreshCommand = new(async _ => await RefreshAsync(), () => CanRefresh);
        FlashCommand = new(async _ => await FlashAsync(), () => CanFlash);
        ProbeLanCommand = new(async _ => await ProbeLanAsync(), () => CanEditLan && !string.IsNullOrWhiteSpace(LanAddress));
        ChooseLanCommand = new(async _ => await ChooseLanAsync(), () => CanEditLan);
        UpdateLanCommand = new(async _ => await UpdateLanAsync(), () => CanUpdateLan);
        UseBundledLanCommand=new(async _=>await UseBundledLanAsync(),()=>CanEditLan && lanTarget!=null);
        UseBundledUsbCommand=new(async mode=>await LoadBundledUsbAsync(mode?.ToString()??""),()=>CanChoose);
    }

    public async Task SelectDefaultUsbAsync(string? model)
    {
        string preferred = IsWiredUpgrade || model == FirmwareBoard.Wired.Model ? FirmwareBoard.Wired.Model : FirmwareBoard.Wireless.Model;
        bool alreadySelected=defaultUsbModel==preferred && HasFile;
        defaultUsbModel=preferred;
        if(explicitUsbSelection||alreadySelected||!CanChoose)return;
        do {
            preferred=defaultUsbModel;
            await LoadUsbAsync(null, RequiresWiredSetup ? "wired-partitions" : preferred);
        } while(!explicitUsbSelection && CanChoose && preferred!=defaultUsbModel);
    }

    // Installing the partition table replaces the old application's first sector.
    // Validate and freeze the matching application before allowing that write.
    async Task<(string Path, FirmwareUf2 Image)> PrepareWiredApplicationAsync(string tablePath, bool installed)
    {
        var board = FirmwareBoard.Wired;
        string path = Path.Combine(Path.GetDirectoryName(tablePath)!, BundledFirmware.UsbFileName(board));
        if (!installed && !File.Exists(path))
            path = LatestInstalledUsb(board, false).Path;
        if (!File.Exists(path))
            throw new FileNotFoundException("缺少配套的 SoundConvertBoard.uf2，无法完成首次安装。请先补齐有线板固件。");
        var app = await FirmwareUf2.LoadAsync(path, lifetime.Token);
        if (app.Board != board || app.IsPartitionTable || !app.HasBoardMarker)
            throw new InvalidDataException("配套应用不适用于有线板 A/B 分区，请使用 V0.14.2 或更新的有线板固件。");
        return (path, app);
    }

    public Task LoadFileAsync(string path)
    {
        if(!CanChoose)return Task.CompletedTask;
        explicitUsbSelection=true;
        return LoadUsbAsync(path,null);
    }

    public Task LoadBundledUsbAsync(string model)
    {
        if(!CanChoose)return Task.CompletedTask;
        explicitUsbSelection=true;
        return LoadUsbAsync(null,model);
    }

    (string Path,Version Version) LatestInstalledUsb(FirmwareBoard board,bool partitions)
    {
        string name=BundledFirmware.UsbFileName(board,partitions);
        Version? latest=null;
        string? path=null;
        if(Directory.Exists(firmwareDirectory)){
            foreach(string folder in Directory.EnumerateDirectories(firmwareDirectory)){
                if(!BundledFirmware.TryVersion(Path.GetFileName(folder),out var version)||(latest!=null&&version<=latest))continue;
                string candidate=Path.Combine(folder,name);
                if(!File.Exists(candidate))continue;
                latest=version;path=candidate;
            }
        }
        if(path==null||latest==null)throw new FileNotFoundException($"在 {firmwareDirectory} 中找不到 {name}。请修复安装或选择其他 UF2。");
        return (path,latest);
    }

    async Task LoadUsbAsync(string? path,string? model)
    {
        loading = true; image = null; wiredApplication = null; BoardConfirmed = false; filePath = path??""; error = ""; progress = 0;
        status = "正在校验 UF2 文件…"; RefreshState(); FileChanged();
        try
        {
            FirmwareBoard? expected=null;
            Version? version=null;
            bool partitions=model is "partitions" or "wired-partitions";
            if(model!=null){
                expected=model==FirmwareBoard.Wired.Model || model=="wired-partitions" ? FirmwareBoard.Wired : FirmwareBoard.Wireless;
                if(model!=expected.Model&&!partitions)throw new InvalidDataException("未知 USB 板型。");
                (filePath,version)=LatestInstalledUsb(expected,partitions);
                Changed(nameof(FilePath));
            }
            var loaded = await FirmwareUf2.LoadAsync(filePath, lifetime.Token);
            if (IsWiredUpgrade && loaded.Board != FirmwareBoard.Wired)
                throw new InvalidDataException($"所选文件适用于 {loaded.Board.Model}，请选择 {FirmwareBoard.Wired.Model} 有线板固件。");
            if(expected!=null && (loaded.Board!=expected||loaded.IsPartitionTable!=partitions))
                throw new InvalidDataException("安装目录中的 UF2 与所选板型或文件用途不匹配。");
            if (loaded.IsPartitionTable && loaded.Board == FirmwareBoard.Wired)
                wiredApplication = await PrepareWiredApplicationAsync(filePath, model != null);
            if (disposed) return;
            image = loaded;
            status = wiredApplication != null
                ? "第 1 步（共 2 步）· 分区表和应用已校验。写入分区表会覆盖旧固件的启动区，完成第 2 步后声卡才能运行。"
                : loaded.IsPartitionTable
                ? $"已校验 {loaded.Board.Model} 首次安装分区表。写入后还需重新进入 BOOTSEL 安装应用固件。"
                : (version==null?"固件校验通过。":$"已校验安装目录中的 V{version} 固件。")+$"请选择启动盘，核对实物型号 {loaded.Board.Model} 后开始烧写。";
            AddLog($"已校验 {loaded.FileName}（{loaded.Board.Model}），SHA256 {loaded.Sha256}");
        }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception e) { if (!disposed) Fail("固件校验失败", e); }
        finally { loading = false; FileChanged(); RefreshState(); }
    }

    public async Task RefreshAsync()
    {
        if (!CanRefresh) return;
        refreshing = true; RefreshState();
        try
        {
            var found = await access.ScanAsync(lifetime.Token);
            if (disposed) return;
            if (!Drives.SequenceEqual(found))
            {
                var previous = SelectedDrive;
                Drives.Clear(); foreach (var drive in found) Drives.Add(drive);
                SelectedDrive = found.FirstOrDefault(d => d == previous);
                Changed(nameof(DriveSummary));
            }
        }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception e) { if (!disposed) Fail("启动盘扫描失败", e); }
        finally { refreshing = false; RefreshState(); }
    }

    public async Task FlashAsync()
    {
        if (!CanFlash || image is not { } firmware || SelectedDrive is not { } target) return;
        writing = true; error = ""; progress = 0; status = "正在核对目标启动盘并传输固件，请保持 USB 连接…";
        int generation = ++transferGeneration;
        AddLog($"开始传输 {firmware.FileName} → {target.DisplayName}"); RefreshState();
        try
        {
            var reporter = new Progress<int>(value => { if (writing && transferGeneration == generation) { progress = Math.Max(progress, value); Changed(nameof(Progress)); } });
            await new BootselFirmwareWriter(access).TransferAsync(firmware, target, reporter);
            SelectedDrive = null;
            AddLog("文件传输完成，尚未读回 Flash 或验证板卡启动。");
            if (firmware.IsPartitionTable && wiredApplication is { } next)
            {
                // BOOTSEL re-enumerates. Never reuse the drive or confirmation from step one.
                explicitUsbSelection = true;
                (filePath, image) = next;
                progress = 0;
                status = "第 2 步（共 2 步）· 分区表已传输，应用尚未写入。请重新选择并确认同一块板，点「2/2 写入应用固件」。若启动盘未出现，请按住 BOOTSEL 重新接入。";
                AddLog($"已选择 {next.Image.FileName}，SHA256 {next.Image.Sha256}");
                FileChanged();
            }
            else
            {
                wiredApplication = null;
                progress = 100;
                status = firmware.IsPartitionTable
                    ? $"分区表已传输。请重新进入 BOOTSEL，选择 {BundledFirmware.UsbFileName(firmware.Board)} 及对应启动盘，完成首次安装。"
                    : "UF2 文件传输完成。板卡通常会自动重启，请重新连接设备确认固件版本和运行状态。";
                Changed(nameof(FlashAction));
            }
        }
        catch (Exception e)
        {
            Fail("传输未完成或结果无法确认", e);
            AddLog("请按住 BOOTSEL 重新接入、刷新并选择板卡后重试。");
            SelectedDrive = null;
        }
        finally { writing = false; RefreshState(); }
        await RefreshAsync();
    }

    void FileChanged() { foreach (string name in new[] { nameof(FilePath), nameof(FileSummary), nameof(FileDetails), nameof(Sha256), nameof(HasFile), nameof(BoardConfirmationText), nameof(UsbBoardHint), nameof(FlashAction) }) Changed(name); }
    void Fail(string action, Exception e) { error = $"{action}：{e.Message}"; status = action; AddLog(error); RefreshState(); }
    void AddLog(string text) { log += $"[{DateTime.Now:HH:mm:ss}] {text}\n"; if (log.Length > 16000) log = log[^12000..]; Changed(nameof(Log)); }
    void RefreshState()
    {
        foreach (string name in new[] { nameof(IsWriting), nameof(IsLoading), nameof(IsRefreshing), nameof(CanClose), nameof(CanChoose), nameof(CanRefresh), nameof(CanSelectDrive), nameof(CanConfirmBoard), nameof(CanFlash), nameof(Status), nameof(Error), nameof(HasError), nameof(Progress) }) Changed(name);
        ChooseFileCommand.Refresh(); UseBundledUsbCommand.Refresh(); RefreshCommand.Refresh(); FlashCommand.Refresh(); RefreshLanState();
    }
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    public void Dispose() { if (disposed) return; if (writing) throw new InvalidOperationException("固件传输期间不能关闭窗口。"); disposed = true; lifetime.Cancel(); lifetime.Dispose(); }
}
