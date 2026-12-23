using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace UsbAudioBridge;

public sealed record FirmwareBoard(string Model, int FlashMiB, int ReservedKiB)
{
    public static readonly FirmwareBoard Wired = new("W5500-EVB-Pico2", 2, 8);
    public static readonly FirmwareBoard Wireless = new("RP2350B-Plus-W", 16, 16);
    public int OtaSlotBytes => this == Wired ? 1012 * 1024 : 1024 * 1024;
    public uint ApplicationEnd => FirmwareUf2.FlashStart + (uint)(FlashMiB * 1024 * 1024 - ReservedKiB * 1024);
}

/// <summary>A frozen UF2 image range-checked against its board's flash layout.</summary>
public sealed class FirmwareUf2
{
    public const uint FlashStart = 0x10000000;
    public const uint ConfigStart = 0x101fe000;
    public const uint ArmSecureFamily = 0xe48bff59;
    // UF2 uses two on-disk bytes per payload byte on these boards.
    public const int MaxFileBytes = 32 * 1024 * 1024;
    readonly byte[] bytes;
    public string FileName { get; }
    public int FileBytes => bytes.Length;
    public int PayloadBytes { get; }
    public uint AddressEnd { get; }
    public string Sha256 { get; }
    public bool HasCompatibilityBlock { get; }
    public bool IsPartitionTable { get; private init; }
    public bool HasBoardMarker { get; private init; }
    public FirmwareBoard Board { get; }

    FirmwareUf2(string fileName, byte[] bytes, int blocks, uint end, bool compatibility, FirmwareBoard board)
    {
        FileName = fileName; this.bytes = bytes; PayloadBytes = blocks * 256;
        AddressEnd = end; HasCompatibilityBlock = compatibility; Board = board;
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static async Task<FirmwareUf2> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(Path.GetExtension(path), ".uf2", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .uf2 固件文件。");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        if (input.Length is < 512 or > MaxFileBytes || input.Length % 512 != 0)
            throw new InvalidDataException("UF2 文件长度无效，文件可能不完整。");
        byte[] data = new byte[(int)input.Length];
        await input.ReadExactlyAsync(data, cancellationToken);
        var image = ParseOwned(data, Path.GetFileName(path));
        string manifestPath = path + ".manifest.json";
        if (!image.IsPartitionTable && (image.Board == FirmwareBoard.Wireless || File.Exists(manifestPath)))
            await image.CheckManifestAsync(manifestPath, cancellationToken);
        return image;
    }

    async Task CheckManifestAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            throw new InvalidDataException($"缺少无线固件清单，请将 {Path.GetFileName(path)} 与 UF2 放在同一目录。");
        await using var stream = File.OpenRead(path);
        await CheckManifestAsync(stream,cancellationToken);
    }
    internal async Task CheckManifestAsync(Stream stream,CancellationToken cancellationToken)
    {
        try
        {
            using var manifest = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = manifest.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("board_model", out var model) || model.ValueKind != JsonValueKind.String || !model.ValueEquals(Board.Model) ||
                !root.TryGetProperty("flash_bytes", out var size) || size.ValueKind != JsonValueKind.Number ||
                !size.TryGetInt32(out var flashBytes) || flashBytes != Board.FlashMiB * 1024 * 1024 ||
                !root.TryGetProperty("sha256", out var hash) || hash.ValueKind != JsonValueKind.String ||
                !string.Equals(hash.GetString(), Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("固件与清单中的板型、Flash 容量或 SHA256 不匹配，请选择同一构建的 UF2 和清单。");
        }
        catch (JsonException ex) { throw new InvalidDataException("固件清单 JSON 格式无效。", ex); }
    }

    public static FirmwareUf2 Parse(ReadOnlySpan<byte> source, string fileName)
    {
        if (source.Length is < 512 or > MaxFileBytes || source.Length % 512 != 0)
            throw new InvalidDataException("UF2 文件长度无效，文件可能不完整。");
        // Keep the exact bytes that passed validation, even if the source file later changes.
        return ParseOwned(source.ToArray(), fileName);
    }

    static FirmwareUf2 ParseOwned(byte[] data, string fileName)
    {
        // Only the exact picotool bootstrap tables may use absolute-family writes.
        if (data.Length == 512)
        {
            var partitionBoard = Convert.ToHexString(SHA256.HashData(data)) switch
            {
                "3C59EE944260CF352B4C3952E041A3A511A7C9DB99AE2085B61693451561E97D" => FirmwareBoard.Wireless,
                "9BEEC147621DD4AB9E4E3D5936244986BFE9853220DE2021ECFEE9B7C529BEEC" => FirmwareBoard.Wired,
                _ => null
            };
            if (partitionBoard != null)
                return new(fileName, data, 1, FlashStart + 256, false, partitionBoard) { IsPartitionTable = true };
        }
        byte[] logicalPayload = new byte[data.Length / 2];
        var numbers = new HashSet<uint>(); var addresses = new HashSet<uint>();
        uint? expected = null; uint end = FlashStart; bool compatibility = false;
        for (int offset = 0; offset < data.Length; offset += 512)
        {
            var block = data.AsSpan(offset, 512);
            uint U(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + at, 4));
            if (U(0) != 0x0a324655 || U(4) != 0x9e5d5157 || U(508) != 0x0ab16f30)
                throw new InvalidDataException($"第 {offset / 512 + 1} 个 UF2 块损坏。");
            uint flags = U(8), address = U(12), payload = U(16), number = U(20), count = U(24), family = U(28);
            // picotool's RP2350-E10 workaround: an ignored absolute-family block.
            // It has a separate block count and is not writable application data.
            if (family == 0xe48bff57 && offset == 0 && flags == 0xa000 && address == 0x10ffff00 &&
                payload == 256 && number == 0 && count == 2 &&
                block.Slice(32, 256).IndexOfAnyExcept((byte)0xef) < 0 &&
                U(288) == 0x9957e304 && block.Slice(292, 216).IndexOfAnyExcept((byte)0) < 0)
            { compatibility = true; continue; }
            if (family != ArmSecureFamily || flags != 0x2000)
                throw new InvalidDataException("仅支持本项目使用的 RP2350 Arm-S Flash UF2；不支持此芯片类型或 UF2 标志。");
            if (payload != 256 || address % 256 != 0 || address < FlashStart || (ulong)address + payload > FirmwareBoard.Wireless.ApplicationEnd)
                throw new InvalidDataException("UF2 数据块的大小或 Flash 写入范围无效。");
            if (count == 0 || count > data.Length / 512 || number >= count || !numbers.Add(number) || !addresses.Add(address))
                throw new InvalidDataException("UF2 块编号、总数或地址存在错误或重复。");
            // This project's flash image is contiguous from XIP base. Keep the UF2
            // block number aligned with the physical page used by ROM sector erasure.
            if ((ulong)address != FlashStart + (ulong)number * 256)
                throw new InvalidDataException("UF2 块编号与 Flash 页地址不匹配，不是本项目支持的连续固件镜像。");
            block.Slice(32, 256).CopyTo(logicalPayload.AsSpan(checked((int)number * 256)));
            expected ??= count;
            if (expected != count) throw new InvalidDataException("UF2 各块的总数不一致。");
            end = Math.Max(end, address + payload);
        }
        if (expected is null || numbers.Count != expected || !addresses.Contains(FlashStart))
            throw new InvalidDataException("UF2 镜像缺少固件块或 Flash 起始块，文件可能不完整。");
        // Match in flash address order, even when the marker straddles two UF2 blocks.
        var payloadBytes = logicalPayload.AsSpan(0, numbers.Count * 256);
        var board = FirmwareBoard.Wired; // Existing wired releases have no board marker.
        int marker = payloadBytes.IndexOf("UAB_IMAGE:"u8);
        if (marker >= 0)
        {
            if (payloadBytes[marker..].StartsWith("UAB_IMAGE:RP2350B-Plus-W:16MiB:V1"u8))
                board = FirmwareBoard.Wireless;
            else if (!payloadBytes[marker..].StartsWith("UAB_IMAGE:W5500-EVB-Pico2:2MiB:V1"u8))
                throw new InvalidDataException("固件包含不支持的板型标记。");
            if (board == FirmwareBoard.Wired && payloadBytes.Length > board.OtaSlotBytes)
                throw new InvalidDataException("镜像超出目标板卡的 A/B 应用分区。");
        }
        if (end > board.ApplicationEnd)
            throw new InvalidDataException($"镜像超出 {board.Model} 的应用区，末尾 {board.ReservedKiB} KiB 为保留区。");
        return new(fileName, data, numbers.Count, end, compatibility, board) { HasBoardMarker = marker >= 0 };
    }

    internal async Task CopyToAsync(Stream destination, IProgress<int>? progress)
    {
        for (int offset = 0; offset < bytes.Length; offset += 16384)
        {
            int size = Math.Min(16384, bytes.Length - offset);
            // Once transfer starts, finish it rather than offering a partial-flash cancellation.
            await destination.WriteAsync(bytes.AsMemory(offset, size));
            progress?.Report(Math.Min(99, (int)((offset + size) * 100L / bytes.Length)));
        }
        await destination.FlushAsync();
    }
}

public sealed record BootselDrive(string RootPath, string VolumeIdentity, string Label, string BoardId)
{
    public string DisplayName => $"{RootPath}  {Label} · {BoardId}";
}

public interface IBootselDriveAccess
{
    Task<IReadOnlyList<BootselDrive>> ScanAsync(CancellationToken cancellationToken = default);
    // Implementations must revalidate the chosen volume before creating a file.
    Task<Stream> OpenFirmwareAsync(BootselDrive target);
}

public sealed class BootselFirmwareWriter(IBootselDriveAccess drives)
{
    public async Task TransferAsync(FirmwareUf2 image, BootselDrive target, IProgress<int>? progress = null)
    {
        await using (var destination = await drives.OpenFirmwareAsync(target))
            await image.CopyToAsync(destination, progress);
        // 100 means all bytes, flush and handle close completed; it is not flash readback verification.
        progress?.Report(100);
    }
}
