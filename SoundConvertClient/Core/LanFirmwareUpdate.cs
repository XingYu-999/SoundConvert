using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace UsbAudioBridge;

public sealed class LanFirmwarePackage
{
    const int HeaderBytes = 112;
    readonly byte[] file;
    public FirmwareBoard Board { get; }
    public string Version { get; }
    public int Length => file.Length - HeaderBytes;
    public string FileDigest { get; }
    internal string Header => Convert.ToHexString(file.AsSpan(0, HeaderBytes));
    internal string Chunk(int offset, int count) => Convert.ToHexString(file.AsSpan(HeaderBytes + offset, count));

    LanFirmwarePackage(byte[] bytes)
    {
        file = bytes;
        FileDigest = Convert.ToHexString(SHA256.HashData(bytes));
        var data = bytes.AsSpan();
        if (!data[..4].SequenceEqual("SCF1"u8)) throw new InvalidDataException("不支持的局域网升级包格式。");
        Board = data[4..8].SequenceEqual("WIFI"u8) ? FirmwareBoard.Wireless :
            data[4..8].SequenceEqual("W550"u8) ? FirmwareBoard.Wired : throw new InvalidDataException("未知的升级包板型。");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) != Length || Length < 4096 || Length % 256 != 0 ||
            Length > Board.OtaSlotBytes || data[15] != 0)
            throw new InvalidDataException("升级包长度或版本字段无效。");
        if (!SHA256.HashData(data[HeaderBytes..]).AsSpan().SequenceEqual(data[16..48]))
            throw new InvalidDataException("升级包 SHA-256 校验失败，请重新选择完整文件。");
        Version = $"V{data[14]}.{data[13]}.{data[12]}";
    }

    public static async Task<LanFirmwarePackage> LoadAsync(string path, CancellationToken ct = default)
    {
        var expected = path switch
        {
            BundledFirmware.WiredPackage => FirmwareBoard.Wired,
            BundledFirmware.WirelessPackage => FirmwareBoard.Wireless,
            _ => null
        };
        await using var stream = expected != null ? BundledFirmware.Open(path["builtin:".Length..]) : File.OpenRead(path);
        if (stream.Length is < HeaderBytes or > (HeaderBytes + 2 * 1024 * 1024))
            throw new InvalidDataException("升级包大小无效。");
        byte[] bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, ct);
        var package=new LanFirmwarePackage(bytes);
        if(expected != null && (package.Board!=expected || package.Version!=BundledFirmware.ReleaseFor(expected.Model)))
            throw new InvalidDataException("内置签名固件与桌面版本不匹配。");
        return package;
    }
}

public sealed record LanFirmwareTarget(string Address, int Port, string DeviceId, ulong Boot, string Model,
    string Version, int Slot, int ChunkBytes, string? LocalAddress, bool SignedRestore=false);

public static class LanFirmwareUpdate
{
    public static bool IsRollback(LanFirmwarePackage package,LanFirmwareTarget target)
    {
        if(!BundledFirmware.TryVersion(package.Version,out var chosen)||!BundledFirmware.TryVersion(target.Version,out var running))
            throw new InvalidDataException("无法确认目标或固件包版本。");
        return chosen<running;
    }
    public static async Task<LanFirmwareTarget> ProbeAsync(string address, int port, CancellationToken ct = default,
        string? localAddress = null)
    {
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("请输入板卡的 IPv4 地址。");
        await using var session = new ControlSession();
        await session.ConnectAsync(ip.ToString(), port, ct, localAddress).ConfigureAwait(false);
        return await InspectAsync(session, port, localAddress, ct).ConfigureAwait(false);
    }

    public static async Task<LanFirmwareTarget> InspectAsync(ControlSession session, int port, string? localAddress, CancellationToken ct)
    {
        JsonElement info;
        try { info = await session.RequestAsync("OTA_INFO", ct: ct).ConfigureAwait(false); }
        catch (DeviceException ex) when (ex.Code is "NOT_IMPLEMENTED" or "NOT_SUPPORTED" or "UNKNOWN_OP")
        { throw new InvalidDataException("设备固件未提供局域网升级。请通过 BOOTSEL 依次安装对应板型的分区表和应用固件。", ex); }
        if(!info.TryGetProperty("version",out var version)||version.ValueKind!=JsonValueKind.String||!BundledFirmware.TryVersion(version.GetString(),out _))throw new InvalidDataException("无法识别固件版本。请使用 USB 烧写恢复。");
        int chunk = info.GetProperty("chunk_bytes").GetInt32(), slot = info.GetProperty("slot").GetInt32();
        if (info.GetProperty("protocol").GetInt32() != 1 || chunk is < 256 or > 3072 || chunk % 256 != 0)
            throw new InvalidDataException("设备的局域网升级协议不兼容。");
        if (slot is not (0 or 1) && info.TryGetProperty("layout_status", out var layout) && layout.GetString()=="FLASH_UNAVAILABLE")
            throw new InvalidDataException("板卡未识别到受支持的 Flash，已禁止局域网升级。请核对实物板型和 Flash 型号。");
        if (slot is not (0 or 1)) throw new InvalidDataException("板卡已连接，但未识别到可用的 A/B 分区。请在「USB 烧写」依次安装对应板型的分区表和应用固件后重试。");
        if (info.GetProperty("trial_pending").GetBoolean()) throw new InvalidDataException("新固件仍在试启动，请稍后检查。");
        return new(session.Address, port, session.DeviceId, session.Boot, info.GetProperty("board_model").GetString()!,
            info.GetProperty("version").GetString()!, slot, chunk, localAddress,
            info.TryGetProperty("signed_restore_v1",out var restore)&&restore.ValueKind==JsonValueKind.True);
    }

    public static async Task<LanFirmwareTarget> TransferAsync(LanFirmwarePackage package, LanFirmwareTarget target,
        IProgress<int>? progress = null, CancellationToken ct = default,bool restoreOlder=false)
    {
        if (package.Board.Model != target.Model) throw new InvalidDataException("升级包与目标板型不匹配。");
        await using (var session = new ControlSession())
        {
            await session.ConnectAsync(target.Address, target.Port, ct, target.LocalAddress).ConfigureAwait(false);
            if (await InspectAsync(session, target.Port, target.LocalAddress, ct).ConfigureAwait(false) != target)
                throw new InvalidOperationException("设备或启动状态已改变，请重新检查目标设备。");
            await UploadAsync(session, package, target, progress, ct,restoreOlder).ConfigureAwait(false);
        }
        return await WaitForBootAsync(package, target, progress, ct).ConfigureAwait(false);
    }

    public static async Task UploadAsync(ControlSession session, LanFirmwarePackage package, LanFirmwareTarget target,
        IProgress<int>? progress, CancellationToken ct,bool restoreOlder=false)
    {
        if (session.DeviceId != target.DeviceId || session.Boot != target.Boot || package.Board.Model != target.Model)
            throw new InvalidOperationException("升级目标已改变，请重新检查设备。");
        bool rollback=IsRollback(package,target);
        if(rollback && (!restoreOlder || !target.SignedRestore))
            throw new InvalidOperationException("此版本回退需要明确选择支持签名恢复的设备，或通过 USB BOOTSEL 烧写。");
        try {
            await session.RequestAsync(rollback?"OTA_RESTORE":"OTA_BEGIN", new { header = package.Header }, ct: ct).ConfigureAwait(false);
            for (int offset = 0; offset < package.Length; offset += target.ChunkBytes)
            {
                int count = Math.Min(target.ChunkBytes, package.Length - offset);
                await session.RequestAsync("OTA_WRITE", new { offset, hex = package.Chunk(offset, count) }, ct: ct).ConfigureAwait(false);
                progress?.Report((offset + count) * 98 / package.Length);
            }
            try { await session.RequestAsync("OTA_FINISH", ct: ct).ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or SocketException or OperationCanceledException)
            { /* Reboot may close TCP before the last acknowledgement. Verify the running slot below. */ }
        }
        catch (DeviceException ex) {
            throw new InvalidOperationException(ex.Code switch {
                "BUSY_OWNER" or "OTA_BUSY" or "OTA_USB_BUSY" => "设备正被其他控制会话、音频或配置操作占用，请在操作结束后重试。",
                "OTA_SIGNATURE" => "板卡拒绝了升级签名，请选用与首次安装固件相同签名密钥生成的包。",
                "OTA_VERSION" => "设备拒绝了此版本或恢复方式，请核对所选固件。",
                _ => $"板卡拒绝升级（{ex.Code}）。"
            }, ex);
        }
    }

    public static async Task<LanFirmwareTarget> WaitForBootAsync(LanFirmwarePackage package, LanFirmwareTarget target,
        IProgress<int>? progress, CancellationToken ct)
    {
        progress?.Report(99);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        try {
            while (true) {
                await Task.Delay(1000, timeout.Token).ConfigureAwait(false);
                LanFirmwareTarget running;
                try { running = await ProbeAsync(target.Address, target.Port, timeout.Token, target.LocalAddress).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or OperationCanceledException or InvalidDataException)
                { continue; }
                if (running.DeviceId != target.DeviceId) throw new InvalidOperationException("目标地址上的设备身份已改变，无法确认升级。");
                if (running.Boot == target.Boot) continue;
                if (running.Slot != 1 - target.Slot || running.Version != package.Version || running.Model != target.Model)
                    throw new InvalidOperationException($"设备已重启，实际运行 {running.Version}（分区 {(running.Slot == 0 ? "A" : "B")}），升级未生效。");
                progress?.Report(100);
                return running;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("升级已提交，75 秒内未在原地址确认启动。请在设备页搜索板卡，核对当前版本。"); }
    }
}
