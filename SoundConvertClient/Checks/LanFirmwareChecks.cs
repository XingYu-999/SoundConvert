using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace UsbAudioBridge.Checks;

static class LanFirmwareChecks
{
    const string Identity = "00112233445566778899aabbccddeeff";

    public static async Task RunAsync(string path)
    {
        var firmware = await LanFirmwarePackage.LoadAsync(path);
        var original = await File.ReadAllBytesAsync(path);
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var partitions = await FirmwareUf2.LoadAsync(Path.Combine(folder, BundledFirmware.UsbFileName(firmware.Board,true)));
        if (!partitions.IsPartitionTable || partitions.Board != firmware.Board)
            throw new Exception("Bootstrap table rejected");
        var usb = await File.ReadAllBytesAsync(Path.Combine(folder, BundledFirmware.UsbFileName(firmware.Board)));
        var pages = Enumerable.Range(0, usb.Length/512).Select(i=>i*512)
            .Where(at=>BitConverter.ToUInt32(usb,at+28)==FirmwareUf2.ArmSecureFamily)
            .OrderBy(at=>BitConverter.ToUInt32(usb,at+20)).SelectMany(at=>usb[(at+32)..(at+288)]).ToArray();
        if (!pages.AsSpan().SequenceEqual(original.AsSpan(112))) throw new Exception("USB and LAN applications differ");
        string temporary = Path.GetTempFileName();
        try {
            byte[] damaged = (byte[])original.Clone();
            damaged[^1] ^= 1;
            await File.WriteAllBytesAsync(temporary, damaged);
            try { await LanFirmwarePackage.LoadAsync(temporary); throw new Exception("Damaged payload accepted"); }
            catch (InvalidDataException) { }
        } finally { File.Delete(temporary); }
        foreach (var (rollback,restore) in new[] { (false,false),(true,false),(false,true) })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var ct = timeout.Token;
            async Task Serve()
            {
                for (int connection = 0; connection < 3; connection++)
                {
                    using var client = await listener.AcceptTcpClientAsync(ct);
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    ulong boot = connection < 2 ? 1UL : 2UL;
                    async Task<JsonElement> Read(string op)
                    {
                        var frame = await Wire.ReadAsync(stream, ct);
                        using var doc = JsonDocument.Parse(frame.Payload);
                        if (doc.RootElement.GetProperty("op").GetString() != op) throw new Exception($"Expected {op}");
                        return doc.RootElement.GetProperty("args").Clone();
                    }
                    uint id = 0;
                    async Task Reply(object data) {
                        ++id;
                        await stream.WriteAsync(Wire.Control(2, id, id - 1, boot,
                            JsonSerializer.SerializeToUtf8Bytes(new { ok = true, data })), ct);
                    }
                    await Read("HELLO");
                    await Reply(new { protocol = 1, connection_mode = "open", device_id = Identity, boot_id = boot.ToString(), owner = true });
                    await Read("OTA_INFO");
                    await Reply(new { protocol = 1, board_model = firmware.Board.Model, version = restore && connection<2 ? "V99.0.0" : firmware.Version, signed_restore_v1=restore,
                        slot = connection == 2 && !rollback ? 1 : 0, chunk_bytes = 2048, trial_pending = false });
                    if (connection != 1) continue;
                    var begin = await Read(restore?"OTA_RESTORE":"OTA_BEGIN");
                    if (!Convert.FromHexString(begin.GetProperty("header").GetString()!).AsSpan().SequenceEqual(original.AsSpan(0,112)))
                        throw new Exception("Signing header changed during transfer");
                    await Reply(new {});
                    for (int at = 0; at < firmware.Length; at += 2048) {
                        var write = await Read("OTA_WRITE");
                        var chunk = Convert.FromHexString(write.GetProperty("hex").GetString()!);
                        if (write.GetProperty("offset").GetInt32() != at || chunk.Length != Math.Min(2048, firmware.Length-at) ||
                            !chunk.AsSpan().SequenceEqual(original.AsSpan(112+at, chunk.Length))) throw new Exception("Wrong firmware chunk");
                        await Reply(new {});
                    }
                    await Read("OTA_FINISH"); // Close before ACK to exercise ambiguous commit.
                }
            }
            var server = Serve();
            LanFirmwareTarget target;
            await using (var connected = new ControlSession()) {
                await connected.ConnectAsync("127.0.0.1", port, ct, "127.0.0.1");
                if (connected.NetworkInterfaceAddress != "127.0.0.1" || connected.NetworkPort != port)
                    throw new Exception("Connected socket must identify the original IPv4 adapter and control port");
                target = await LanFirmwareUpdate.InspectAsync(connected, connected.NetworkPort, connected.NetworkInterfaceAddress, ct);
            }
            try {
                await LanFirmwareUpdate.TransferAsync(firmware, target with { Model = firmware.Board == FirmwareBoard.Wired ? FirmwareBoard.Wireless.Model : FirmwareBoard.Wired.Model }, ct: ct);
                throw new Exception("Cross-board transfer accepted");
            } catch (InvalidDataException) { }
            try {
                var result = await LanFirmwareUpdate.TransferAsync(firmware, target, ct: ct,restoreOlder:restore);
                if (rollback || result.Boot == target.Boot || result.Slot != 1) throw new Exception("Incorrect post-reboot result");
            } catch (InvalidOperationException ex) when (rollback && ex.Message.Contains("升级未生效")) { }
            await server;
        }
        Console.WriteLine("PASS: signed package and partition file, damaged/wrong-board rejection, full TCP upload, lost final ACK, reboot identity/slot and rollback");
    }
}
