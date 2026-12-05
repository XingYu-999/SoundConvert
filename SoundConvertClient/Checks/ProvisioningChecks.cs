using System.Text;
using System.Text.Json;
using UsbAudioBridge.Provisioning;

namespace UsbAudioBridge.Checks;

public static class ProvisioningChecks
{
    public static async Task<int> RunAsync()
    {
        int count = 0;
        void Check(bool value) { count++; if (!value) throw new InvalidOperationException("USB provisioning regression"); }
        void Reject(Action action) { try { action(); } catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException or JsonException) { count++; return; } throw new InvalidOperationException("Invalid provisioning frame accepted"); }
        Check(ProvisioningCodec.Crc32("123456789"u8) == 0xcbf43926);
        var bytes = Encoding.UTF8.GetBytes("{\"ok\":true,\"data\":{\"ssid\":\"实验室\"}}");
        var frame = ProvisioningCodec.Encode(17, bytes, 2);
        Check(ProvisioningCodec.Decode(frame, 17).GetProperty("data").GetProperty("ssid").GetString() == "实验室");
        for (int i = 0; i < frame.Length; i++) { var bad = frame.ToArray(); bad[i] ^= 1; Reject(() => ProvisioningCodec.Decode(bad, 17)); }
        Reject(() => ProvisioningCodec.Decode(frame, 18)); Reject(() => ProvisioningCodec.Decode(frame[..^1], 17));
        Reject(() => ProvisioningCodec.Encode(1, new byte[4097])); Reject(() => ProvisioningCodec.Encode(0, bytes));
        var channel = new SimulatedChannel(); var client = new ProvisioningClient(channel);
        var hello = await client.HelloAsync(); Check(client.BootId == "123" && client.DeviceId == "abc");
        await client.CommandAsync("GET_OPERATION"); Check(channel.LastBoot == "123");
        channel.WrongBoard = true; Reject(() => client.HelloAsync().GetAwaiter().GetResult());
        byte[] wireless = new byte[1024];
        "UAB_IMAGE:RP2350B-Plus-W:16MiB:V1"u8.CopyTo(wireless.AsSpan(64));
        Reject(() => FirmwareUf2.Parse(wireless, "wireless.uf2"));
        return count;
    }
    sealed class SimulatedChannel : IProvisioningChannel
    {
        public string? LastBoot; public bool WrongBoard;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<JsonElement> RequestAsync(object request, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
            LastBoot = doc.RootElement.TryGetProperty("boot_id", out var boot) ? boot.GetString() : null;
            using var reply = JsonDocument.Parse(JsonSerializer.Serialize(new { ok = true, data = new { boot_id = "123", device_id = "abc", board_model = WrongBoard ? "W5500-EVB-Pico2" : "RP2350B-Plus-W" } }));
            return Task.FromResult(reply.RootElement.Clone());
        }
    }
}
