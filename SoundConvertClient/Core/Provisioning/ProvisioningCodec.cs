using System.Buffers.Binary;
using System.Text.Json;

namespace UsbAudioBridge.Provisioning;

public static class ProvisioningCodec
{
    public const int MaxPayload = 4096;
    public static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xedb88320u & (0u - (crc & 1)));
        }
        return ~crc;
    }

    public static byte[] Encode(uint id, ReadOnlySpan<byte> payload, byte type = 1)
    {
        if (id == 0 || payload.Length > MaxPayload) throw new ArgumentOutOfRangeException(nameof(payload));
        byte[] frame = new byte[payload.Length + 20];
        "UABP"u8.CopyTo(frame); frame[4] = 1; frame[5] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), id);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), (uint)payload.Length);
        payload.CopyTo(frame.AsSpan(16));
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(16 + payload.Length), Crc32(frame.AsSpan(0, 16 + payload.Length)));
        return frame;
    }

    public static JsonElement Decode(ReadOnlySpan<byte> frame, uint id)
    {
        if (frame.Length < 20 || !frame[..4].SequenceEqual("UABP"u8) || frame[4] != 1 || frame[5] != 2 || frame[6] != 0 || frame[7] != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(frame[8..]) != id) throw new InvalidDataException("USB 配网响应头无效。");
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(frame[12..]);
        if (n > MaxPayload || frame.Length != n + 20 || Crc32(frame[..^4]) != BinaryPrimitives.ReadUInt32LittleEndian(frame[^4..]))
            throw new InvalidDataException("USB 配网响应长度或 CRC 无效。");
        using var json = JsonDocument.Parse(frame.Slice(16, (int)n).ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("USB 配网响应必须为对象。");
        return json.RootElement.Clone();
    }
}

public interface IProvisioningChannel : IAsyncDisposable
{
    Task<JsonElement> RequestAsync(object request, TimeSpan? timeout = null, CancellationToken cancellationToken = default);
}

public sealed class ProvisioningClient(IProvisioningChannel channel)
{
    public string BootId { get; private set; } = "";
    public string DeviceId { get; private set; } = "";
    public async Task<JsonElement> HelloAsync(CancellationToken ct = default)
    {
        var reply = await channel.RequestAsync(new { op = "HELLO" }, cancellationToken: ct);
        var data = RequireSuccess(reply);
        if (data.GetProperty("board_model").GetString() != "RP2350B-Plus-W") throw new InvalidDataException("此入口仅接受 RP2350B-Plus-W 无线板。");
        BootId = data.GetProperty("boot_id").GetString()!; DeviceId = data.GetProperty("device_id").GetString()!;
        return data;
    }
    public async Task<JsonElement> CommandAsync(string op, Dictionary<string, object?>? fields = null, CancellationToken ct = default)
    {
        var request = fields is null ? new Dictionary<string, object?>() : new(fields);
        request["op"] = op; request["boot_id"] = BootId;
        return RequireSuccess(await channel.RequestAsync(request, cancellationToken: ct));
    }
    public static JsonElement RequireSuccess(JsonElement reply)
    {
        if (!reply.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            throw new InvalidOperationException(reply.TryGetProperty("code", out var code) ? code.GetString() : "INVALID_RESPONSE");
        return reply.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
