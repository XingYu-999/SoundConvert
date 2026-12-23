using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
namespace UsbAudioBridge;

public sealed class ControlSession : IAsyncDisposable
{
    bool wirelessBoard;
    public bool FirmwareMaintenanceOnly { get; set; }
    readonly ControlRequestTrace?[] traces = new ControlRequestTrace[64]; long traceSequence;
    TcpClient? client; Stream? transport; readonly SemaphoreSlim gate = new(1); readonly ControlRequestScheduler scheduler = new(); bool connected; uint nextId = 1; ulong txSeq, rxSeq; public ulong Boot { get; private set; }
    public bool IsOwner{get;private set;}public string DeviceId { get; private set; } = ""; public string Address { get; private set; } = ""; public event Action<JsonElement>? EventReceived;
    public bool IsConnected => connected;
    public int NetworkPort => (client?.Client.RemoteEndPoint as IPEndPoint)?.Port ?? 0;
    public string? NetworkInterfaceAddress {
        get {
            var ip = (client?.Client.LocalEndPoint as IPEndPoint)?.Address;
            return ip?.IsIPv4MappedToIPv6 == true ? ip.MapToIPv4().ToString() : ip?.ToString();
        }
    }
    public CancellationToken OperationCancellation { get; set; }
    public async Task ConnectAsync(string address, int port, CancellationToken ct = default, string? local = null)
    {
        client=new TcpClient();
        await OpenAsync(address,async token=>{
            if(local is not null)client.Client.Bind(new IPEndPoint(IPAddress.Parse(local),0));
            await client.ConnectAsync(IPAddress.Parse(address),port,token).ConfigureAwait(false);
            client.NoDelay=true;return client.GetStream();
        },ct).ConfigureAwait(false);
    }
    public async Task OpenAsync(string address,Func<CancellationToken,Task<Stream>> open,CancellationToken ct=default)
    {
        var caller=ct;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(client is null?8:5));ct=timeout.Token;
        try
        {
        transport=await open(ct).ConfigureAwait(false);Address=address;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { op = "HELLO", args = new { protocol_min = 1, protocol_max = 1, client_id = "SoundConvertClient", connection_mode = "open" } });
        await transport!.WriteAsync(Wire.Control(1, nextId++, 0, 0, payload), ct).ConfigureAwait(false);
        ControlFrame response;
        try { response = await Wire.ReadAsync(transport!, ct).ConfigureAwait(false); }
        catch (EndOfStreamException error)
        {
            CloseTransport();
            throw new InvalidDataException("开发板未完成直接连接握手，请确认已更新为免配对固件。", error);
        }
        if (response.Kind != 2 || response.RequestId != 1 || response.Sequence != 0) throw new InvalidDataException("Invalid HELLO response");
        var data = CheckResponse(response.Payload);
        if (!data.TryGetProperty("connection_mode", out var mode) || mode.GetString() != "open")
            throw new InvalidDataException("开发板固件不支持直接连接，请更新为免配对固件。");
        DeviceId = data.GetProperty("device_id").GetString()!;
        if (DeviceId.Length != 32 || Convert.FromHexString(DeviceId).Length != 16) throw new InvalidDataException("Invalid device identity");
        Boot = ulong.Parse(data.GetProperty("boot_id").GetString()!);
        if (Boot == 0 || response.Boot != Boot || data.GetProperty("protocol").GetInt32() != 1) throw new InvalidDataException("HELLO boot/protocol mismatch");
        IsOwner = data.TryGetProperty("owner", out var owner) && owner.ValueKind == JsonValueKind.True;
        connected = true;
        }
        catch(OperationCanceledException error)when(!caller.IsCancellationRequested&&timeout.IsCancellationRequested)
        { CloseTransport();throw new TimeoutException("连接开发板超时（传输或身份校验未响应）。",error); }
        catch{CloseTransport();throw;}
    }
    void CloseTransport(){transport?.Dispose();client?.Dispose();}
    public object ControlStatistics => new { scheduler = scheduler.Statistics, clock_frequency = System.Diagnostics.Stopwatch.Frequency,
        requests = Enumerable.Range(0, traces.Length).Select(i => Volatile.Read(ref traces[i])).Where(x => x is not null).OrderBy(x => x!.EnqueuedTimestamp).ToArray() };
    public Task<JsonElement> RequestAsync(string op, object? args = null, string? revision = null, CancellationToken ct = default) =>
        ScheduleTracedAsync(op, args, revision, ct, null, 0);
    // Playback and capture share one ordered TCP stream. A local stop may
    // cancel queued work, but an issued request must consume its whole reply
    // before STOP or the other direction's next request can use the stream.
    internal Task<JsonElement> RequestAudioAsync(string op, object? args = null, CancellationToken ct = default) =>
        ScheduleTracedAsync(op, args, null, ct, null, 0, drainResponse: true);
    public Task<JsonElement> RequestGuardedAsync(string op, object? args, Func<bool> canSend, long deadlineTimestamp, CancellationToken ct = default) =>
        ScheduleTracedAsync(op, args, null, ct, canSend, deadlineTimestamp);
    async Task<JsonElement> ScheduleTracedAsync(string op, object? args, string? revision, CancellationToken ct, Func<bool>? canSend, long deadlineTimestamp, bool drainResponse = false)
    {
        if(FirmwareMaintenanceOnly && op is not ("GET_INFO" or "GET_FIRMWARE_VERSION" or "OTA_INFO" or "OTA_BEGIN" or "OTA_RESTORE" or "OTA_WRITE" or "OTA_FINISH"))
            throw new InvalidOperationException("固件版本不兼容，此连接仅用于固件维护。");
        string? operationId = ControlOperationContext.Current; long enqueued = System.Diagnostics.Stopwatch.GetTimestamp(); bool recorded = false;
        void Record(uint id, long sent, long ack, string state, string? error)
        {
            recorded = true; long slot = Interlocked.Increment(ref traceSequence) - 1;
            Volatile.Write(ref traces[(int)(slot % traces.Length)], new(operationId, op, id, enqueued, sent, ack, System.Diagnostics.Stopwatch.GetTimestamp(), state, error));
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, OperationCancellation);
        ct = linked.Token;
        try
        {
            return await scheduler.ScheduleAsync(op, token =>
            {
                if (canSend is not null && !canSend()) throw new InvalidOperationException("设备会话或 USB 状态已改变，操作未发送。");
                token.ThrowIfCancellationRequested();
                // RequestCoreAsync still enforces the network timeout. Session
                // disposal closes the transport even while draining a response.
                return RequestCoreAsync(op, args, revision, drainResponse ? CancellationToken.None : token, Record);
            }, ct, deadlineTimestamp).ConfigureAwait(false);
        }
        catch (Exception error) { if (!recorded) Record(0, 0, 0, "NotSent", error.Message); throw; }
    }
    async Task<JsonElement> RequestCoreAsync(string op, object? args, string? revision, CancellationToken ct, Action<uint, long, long, string, string?> record)
    {
        uint requestId = 0; long sent = 0, ack = 0; string state = "Unknown"; string? failure = null;
        await gate.WaitAsync(ct).ConfigureAwait(false); try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bool wirelessTelemetry = wirelessBoard && (op.StartsWith("GET_",StringComparison.Ordinal) || op is "WIFI_STATUS" or "STREAM_KEEPALIVE");
            timeout.CancelAfter(TimeSpan.FromSeconds(wirelessTelemetry ? 6 : 3)); ct = timeout.Token;
            if (!connected) throw new InvalidOperationException("Not connected");
            uint id = nextId++; requestId = id; var request = new Dictionary<string, object?> { { "op", op }, { "args", args ?? new { } } }; if (revision is not null) request["expected_revision"] = revision;
            byte[] wire = Wire.Control(1, id, ++txSeq, Boot, JsonSerializer.SerializeToUtf8Bytes(request));
            sent = System.Diagnostics.Stopwatch.GetTimestamp();
            await transport!.WriteAsync(wire, ct).ConfigureAwait(false);
            while (true)
            {
                var frame = await Wire.ReadAsync(transport!, ct).ConfigureAwait(false); if (frame.Boot != Boot || frame.Sequence <= rxSeq) throw new InvalidDataException("Stale control response"); rxSeq = frame.Sequence;
                if (frame.Kind == 3 && frame.RequestId == 0) { using var e = JsonDocument.Parse(frame.Payload); EventReceived?.Invoke(e.RootElement.Clone()); continue; }
                if (frame.Kind != 2 || frame.RequestId != id) throw new InvalidDataException("Response request mismatch");
                ack = System.Diagnostics.Stopwatch.GetTimestamp(); var result = CheckResponse(frame.Payload);
                if (op == "GET_INFO") wirelessBoard = result.TryGetProperty("model",out var model) && model.GetString()=="RP2350B-Plus-W";
                state = "Completed"; return result;
            }
        }
        catch (DeviceException error) { state = "Rejected"; failure = error.Message; throw; }
        catch (Exception error) { failure = error.Message; connected = false; CloseTransport(); throw; }
        finally { record(requestId, sent, ack, sent == 0 ? "NotSent" : state, failure); gate.Release(); }
    }
    static JsonElement CheckResponse(byte[] p) { using var d = JsonDocument.Parse(p); var r = d.RootElement; if (!r.GetProperty("ok").GetBoolean()) throw new DeviceException(r.GetProperty("code").ToString(), r.TryGetProperty("message", out var m) ? m.GetString() ?? "" : ""); return r.GetProperty("data").Clone(); }
    public async ValueTask DisposeAsync() { connected = false; CloseTransport(); await scheduler.DisposeAsync().ConfigureAwait(false); }
}
public sealed class DeviceException(string code, string message) : Exception($"{code}: {message}") { public string Code { get; } = code; }
public static class DiscoveryService
{
    public static IEnumerable<(string Name, IPAddress Address, IPAddress Mask)> Interfaces() => NetworkInterface.GetAllNetworkInterfaces().Where(x => x.OperationalStatus == OperationalStatus.Up).SelectMany(x => x.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)).Select(a => (x.Name, a.Address, a.IPv4Mask)));
    public static async Task<IReadOnlyList<Device>> DiscoverAsync(string? local = null, int milliseconds = 1800, CancellationToken ct = default)
    {
        var paths = Interfaces().Where(x => local is null || x.Address.ToString() == local).ToArray();
        if (local is not null && paths.Length == 0) throw new InvalidOperationException("所选网卡 IPv4 已不可用，请刷新网卡后重新选择。");
        var groups = await Task.WhenAll(paths.Select(x => Scan(x.Address, x.Mask, milliseconds, ct))).ConfigureAwait(false); return groups.SelectMany(x => x).DistinctBy(x => (x.DeviceId, x.LocalAddress)).ToList();
    }
    static async Task<List<Device>> Scan(IPAddress local, IPAddress mask, int ms, CancellationToken ct)
    {
        var result = new Dictionary<string, Device>(); using var channel = new UdpBroadcastChannel(local.ToString());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); stop.CancelAfter(ms);
        ulong id = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)); byte[] request = channel.PrepareRequest(DiscoveryCodec.Request(id));
        async Task Send() { for(int i=0;i<3;i++) { await channel.SendAsync(request,stop.Token).ConfigureAwait(false); await Task.Delay(500,stop.Token).ConfigureAwait(false); } }
        var sender=Send();
        try { while(true) { var packet=await channel.ReceiveAsync(stop.Token).ConfigureAwait(false); try { var device=DiscoveryCodec.Parse(packet,id,local.ToString()); result[device.DeviceId]=device; } catch(Exception e) when(e is InvalidDataException or System.Text.DecoderFallbackException or FormatException) { } } }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested) { }
        finally { stop.Cancel(); try { await sender.ConfigureAwait(false); } catch(OperationCanceledException) { } }
        ct.ThrowIfCancellationRequested(); return result.Values.ToList();
    }
}
public sealed partial class AudioReceiver : IAsyncDisposable
{
    public sealed record ReceiveGapEvent(double AtMs,double GapMs,double GcPauseDeltaMs,int Gen0,int Gen1,int Gen2,long Timestamp,long ReceiveStartedTimestamp,double PreviousProcessingMs,double BeforeReceiveMs,double ReceiveCallMs,int SocketAvailableBytes);
    readonly ReceiveGapEvent?[] receiveGaps=new ReceiveGapEvent[16];long receiveGapCount,lastDatagramAt,lastGcPauseTicks,maximumDeliveryGapTicks;
    int lastGc0,lastGc1,lastGc2,receiveThreadId,receiveMmcssError;bool receiveMmcss;
    Thread? receiveThread;
    WifiPlaybackMode? wifiPlaybackMode;
    int repairBufferMs, sendIntervalMs;
    public int SendIntervalMs => Volatile.Read(ref sendIntervalMs);
    public long RepairExpirations => wirelessRepair?.Expirations ?? 0;
    public long RepairRequests => (wirelessRepair?.Requests ?? 0)+Interlocked.Read(ref wiredRepairRequests);
    readonly byte[] wiredNack=new byte[28];
    long wiredRepairRequests, wiredRepairErrors, lastWiredRequest;
    public void SetPlaybackBufferMs(int ms){Volatile.Write(ref repairBufferMs,ms);wirelessRepair?.SetBufferMs(ms);}
    public async Task SetSendIntervalAsync(int ms,CancellationToken ct=default)
    {
        if (ms is <0 or >12) throw new ArgumentOutOfRangeException(nameof(ms));
        await negotiation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var active=Descriptor;
            if(active is null)throw new InvalidOperationException("尚未协商播放流。");
            var reply=await control.RequestAudioAsync("SET_SEND_INTERVAL",new{stream_id=active.StreamId,send_interval_ms=ms},ct:ct).ConfigureAwait(false);
            if(reply.GetProperty("send_interval_ms").GetInt32()!=ms)throw new InvalidDataException("发送间隔未确认。");
            Volatile.Write(ref sendIntervalMs,ms);
        }
        finally{negotiation.Release();}
    }
    readonly bool requestTimedPcm;
    readonly bool indexedPlayback;
    WirelessAudioRepair? wirelessRepair;
    public sealed record SequenceGapEvent(uint FirstMissing,uint Count,uint Received,ulong SampleIndex,double AtMs);
    readonly SequenceGapEvent?[] gapEvents=new SequenceGapEvent[32];long gapEventCount;
    readonly long createdAt=System.Diagnostics.Stopwatch.GetTimestamp();
    object[] GapSnapshot()=>gapEvents.Select(x=>(object?)x).Where(x=>x is not null).Cast<object>().ToArray();
    readonly UdpClient? udpSocket;
    UdpClient udp => udpSocket ?? throw new InvalidOperationException("Bluetooth playback has no UDP socket.");
    readonly Stream? bluetooth;
    public bool IsBluetooth => bluetooth is not null;
    readonly ControlSession control; readonly CancellationTokenSource stop = new();
    readonly AudioFec fec=new();readonly bool requestFec;readonly AudioTransportCodec requestedCodec;readonly int sbcBitpool;readonly int receiveBufferBytes,diagnosticDropEvery;
    long transportBytes,decodedPcmBytes;readonly AudioTiming decodeTiming=new();
    long injectedLossPackets;
    readonly SemaphoreSlim negotiation = new(1);
    readonly SemaphoreSlim recoverySignal = new(0, 1);
    Task? loop, keepalive;
    StreamDescriptor? descriptor;
    uint? preparedStreamId;
    int disposed;
    TaskCompletionSource? probeReceived;
    byte[]? pendingProbe;
    uint generation;
    volatile bool recovering;
    bool haveSequence;
    uint highestSequence;
    long lastAudioTimestamp, recoveryOrigin, lastStreamConfirmation;
    public StreamDescriptor? Descriptor => Volatile.Read(ref descriptor);
    public string? Fault { get; private set; }
    public bool Ended { get; private set; }
    public bool IsRecovering => recovering;
    public bool HasRecentStreamConfirmation
    {
        get
        {
            long timestamp = Interlocked.Read(ref lastStreamConfirmation);
            return timestamp != 0 && !recovering && !Ended && Fault is null && control.IsConnected &&
                !stop.IsCancellationRequested && System.Diagnostics.Stopwatch.GetElapsedTime(timestamp).TotalSeconds < 2;
        }
    }
    public double? LastAudioAgeMs
    {
        get
        {
            long timestamp = Interlocked.Read(ref lastAudioTimestamp);
            return timestamp == 0 ? null : System.Diagnostics.Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds;
        }
    }
    public string State { get; private set; } = "STOPPED";
    public long Received, Accepted, Invalid, NonzeroSamples, Peak;
    public long LeftNonzero, RightNonzero, LeftPeak, RightPeak, FormatRecoveries, StalePackets, ReorderedPackets, SequenceGapPackets;
    public long FastRecoveries, UsbTimelineChanges;
    public long SilenceProbes, ValidStreamGapProbes;
    public double LastRecoveryGapMs { get; private set; }
    public double MaximumRecoveryGapMs { get; private set; }
    public string? RecoveryReason { get; private set; }
    public event Action<AudioPacket>? Packet;
    public event Action<AudioFormat>? FormatChanged;
    readonly int? requestedBoardPort;
    public AudioReceiver(ControlSession control, string local = "0.0.0.0", int port = 49162,bool requestFec=false,int diagnosticDropEvery=0,AudioTransportCodec codec=AudioTransportCodec.Pcm,bool observeClock=false,int? boardPort=null,int sbcBitpool=SbcDecoder.DefaultBitpool,int playbackBufferMs=40,bool timedPcm=false,int sendIntervalMs=0,bool indexedPlayback=false,Stream? bluetoothAudio=null) {
        this.indexedPlayback=indexedPlayback;
        if(sendIntervalMs is <0 or >12 || timedPcm && sendIntervalMs!=0)throw new ArgumentOutOfRangeException(nameof(sendIntervalMs));
        this.sendIntervalMs=sendIntervalMs;
        if(timedPcm && (codec!=AudioTransportCodec.Pcm || requestFec))throw new ArgumentException("2 ms timed playback requires PCM without XOR parity.", nameof(timedPcm));
        requestTimedPcm=timedPcm;repairBufferMs=playbackBufferMs;if(sbcBitpool is < SbcDecoder.MinBitpool or > SbcDecoder.MaxBitpool)throw new ArgumentOutOfRangeException(nameof(sbcBitpool));this.sbcBitpool=sbcBitpool; UdpPortSettings.ValidatePort(port);if(boardPort is {} bp)UdpPortSettings.ValidatePort(bp);requestedBoardPort=boardPort;if(!Enum.IsDefined(codec))throw new ArgumentOutOfRangeException(nameof(codec));requestedCodec=codec;if(diagnosticDropEvery!=0&&(!requestFec||diagnosticDropEvery<8||diagnosticDropEvery%4!=0))throw new ArgumentException("Diagnostic loss requires XOR FEC and an aligned period >=8");this.control = control;this.requestFec=requestFec;this.diagnosticDropEvery=diagnosticDropEvery;this.observeClock=observeClock;
        if (bluetoothAudio is not null)
        {
            if(codec!=AudioTransportCodec.Sbc || requestFec || observeClock || sendIntervalMs!=0 || timedPcm)
                throw new ArgumentException("蓝牙播放需要 SBC，不能同时启用 UDP 纠错、时钟观测或定时发送。");
            bluetooth=bluetoothAudio;
            return;
        }
        udpSocket = new UdpClient(AddressFamily.InterNetwork);try{udp.Client.ExclusiveAddressUse=true;udp.Client.Bind(new IPEndPoint(IPAddress.Parse(local),port));udp.Client.ReceiveBufferSize=1048576;receiveBufferBytes=udp.Client.ReceiveBufferSize;}catch{udp.Dispose();throw;} }
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (loop is not null) throw new InvalidOperationException("Audio receiver already started.");
        if (!IsBluetooth) wifiPlaybackMode = WifiPlaybackMode.TryEnable(control.NetworkInterfaceAddress);
        // Socket continuations on the shared pool can stall behind unrelated
        // work. Keep the single PROBE/audio owner on a blocking receive thread.
        if (!IsBluetooth) udp.Client.ReceiveTimeout=100;
        var completed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);loop=completed.Task;
        receiveThread=new Thread(()=>{try{ReceiveLoop();}finally{completed.TrySetResult();}}){IsBackground=true,Name="UAB audio receive"};
        if(OperatingSystem.IsWindows())receiveThread.Priority=ThreadPriority.AboveNormal;
        receiveThread.Start();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try { await NegotiateAsync(ct).ConfigureAwait(false); break; }
                catch (DeviceException error) when (attempt < 3 && error.Code is "UNSUPPORTED_FORMAT" or "WAITING_USB" or "USB_EMULATION_TRANSITION_BUSY")
                { await Task.Delay(250, ct).ConfigureAwait(false); }
            }
            keepalive = Task.Run(KeepAlive);
            if(observeClock)clockWorker=Task.Run(ClockLoop);
        }
        catch { stop.Cancel(); throw; }
    }
    static AudioFormat InfoFormat(JsonElement info) => AudioFormat.FromJson(info.GetProperty("usb").GetProperty("format"));
    static uint InfoGeneration(JsonElement info) => info.GetProperty("usb").TryGetProperty("generation", out var value) ? Wire.JsonUInt32(value) : 0;
    static bool UsbRunning(JsonElement info) => !info.TryGetProperty("usb_emulation", out var emulation) || emulation.GetProperty("state").GetString() == "RUNNING";
    async Task NegotiateAsync(CancellationToken ct)
    {
        await negotiation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            recovering = true; State = "NEGOTIATING";
            var info = await control.RequestAudioAsync("GET_INFO", ct: ct).ConfigureAwait(false);
            if (!UsbRunning(info))
            {
                string? state = info.GetProperty("usb_emulation").GetProperty("state").GetString();
                throw new DeviceException(state == "FAULT" ? "USB_EMULATION_FAULT" : state == "STOPPED" ? "USB_EMULATION_STOPPED" : "USB_EMULATION_TRANSITION_BUSY",
                    "USB emulation state: " + state);
            }
            AudioFormat requested = InfoFormat(info); uint observedGeneration = InfoGeneration(info);
            int port = IsBluetooth ? 0 : ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            if (requestedCodec == AudioTransportCodec.Sbc && !SbcDecoder.Supports(requested.SampleRate))
                throw new DeviceException("SBC_RATE_UNSUPPORTED","SBC 需要 44.1 或 48 kHz 的 USB 播放格式，请调整 USB 主机采样率或选择其他传输编码。");
            var args = new Dictionary<string,object?>
            {
                ["direction"]="playback", ["receive_port"]=port, ["source_port"]=requestedBoardPort,
                ["packet_frames"]=requestedCodec.PacketFrames(requested), ["buffer_ms"]=4, ["format"]=requested.ToRequest(),
                ["follow_usb"]=true, ["fec_mode"]=requestFec ? "xor4" : "none", ["codec"]=requestedCodec.WireName()
            };
            if (requestedCodec == AudioTransportCodec.Sbc) args["sbc_bitpool"]=sbcBitpool;
            if (IsBluetooth) args["rfcomm_audio_v1"]=true;
            bool offerBundle = !IsBluetooth && !requestFec && info.TryGetProperty("model", out var model) && model.GetString() == "RP2350B-Plus-W";
            if (requestTimedPcm)
            {
                if (!offerBundle) throw new NotSupportedException("2 ms PCM 定时发送需要无线板。");
                args["timed_pcm_2ms"] = true;
            }
            if (SendIntervalMs>0) args["send_interval_ms"]=SendIntervalMs;
            if (offerBundle) { args["audio_bundle_v1"] = true; args["audio_repair_v1"] = true; }
            bool offerWiredRepair=indexedPlayback && !IsBluetooth && !requestFec && requestedCodec!=AudioTransportCodec.Sbc &&
                info.TryGetProperty("model",out var wiredModel) && wiredModel.GetString()==FirmwareBoard.Wired.Model;
            if(offerWiredRepair)args["wired_repair_v1"]=true;
            var prepared = IsBluetooth
                ? await BluetoothAudioFrames.PrepareAsync(control,"STREAM_PREPARE",args,ct).ConfigureAwait(false)
                : await control.RequestAudioAsync("STREAM_PREPARE",args,ct:ct).ConfigureAwait(false);
            // PREPARE reserves a board socket even when later validation or
            // the UDP exchange fails. Dispose must stop that exact reservation.
            uint streamId = Wire.JsonUInt32(prepared.GetProperty("stream_id"));
            preparedStreamId = streamId;
            if((prepared.TryGetProperty("send_interval_ms",out var interval)?interval.GetInt32():0)!=SendIntervalMs)
                throw new NotSupportedException("固件未确认所选定时发送间隔，请更新固件。");
            AudioFormat actual = AudioFormat.FromJson(prepared.GetProperty("format"));
            if (actual != requested) throw new InvalidDataException("Prepared format does not match the observed USB format.");
            int packetFrames = prepared.TryGetProperty("packet_frames", out var frames) ? frames.GetInt32() : actual.PacketFrames;
            if ((prepared.TryGetProperty("codec",out var codec) ? codec.GetString() : "pcm") != requestedCodec.WireName())
                throw new NotSupportedException("开发板未确认所选传输编码，请更新配套固件或选择 PCM。");
            if (requestedCodec == AudioTransportCodec.Sbc && (!prepared.TryGetProperty("sbc_bitpool",out var pool) ||
                !pool.TryGetInt32(out int acceptedPool) || acceptedPool != sbcBitpool))
                throw new InvalidDataException("开发板未确认所选 SBC bitpool。");
            if (packetFrames != requestedCodec.PacketFrames(actual)) throw new InvalidDataException("Unsupported negotiated packet duration.");
            var next = new StreamDescriptor(streamId, Wire.JsonUInt32(prepared.GetProperty("epoch")),
                ulong.Parse(prepared.GetProperty("session_token").GetString()!), prepared.GetProperty("source_port").GetInt32(), port, actual, packetFrames,
                prepared.TryGetProperty("follow_usb", out var follow) && follow.ValueKind == JsonValueKind.True,
                prepared.TryGetProperty("fec_mode",out var fecMode)&&fecMode.GetString()=="xor4",
                requestedCodec,sbcBitpool) {
                    TimedPcm = prepared.TryGetProperty("timed_pcm_2ms",out var timed) && timed.ValueKind == JsonValueKind.True,
                    BundleEnabled = offerBundle && prepared.TryGetProperty("audio_bundle_v1", out var bundle) && bundle.ValueKind == JsonValueKind.True,
                    RepairEnabled = offerBundle && prepared.TryGetProperty("audio_repair_v1", out var repair) && repair.ValueKind == JsonValueKind.True,
                    WiredRepairEnabled = offerWiredRepair && prepared.TryGetProperty("wired_repair_v1",out var wiredRepair) && wiredRepair.ValueKind==JsonValueKind.True
                };
            if (next.TimedPcm != requestTimedPcm || requestTimedPcm && (!next.BundleEnabled || next.FecEnabled))
                throw new NotSupportedException("板卡未确认所选发送方式，请核对无线固件版本。");
            if(requestFec&&!next.FecEnabled)throw new NotSupportedException("开发板不支持网络纠错，请更新配套固件或关闭网络纠错。");
            bool confirmedBt=prepared.TryGetProperty("rfcomm_audio_v1", out var bt) && bt.ValueKind==JsonValueKind.True;
            if (confirmedBt!=IsBluetooth || (IsBluetooth ? next.SourcePort!=0 : next.SourcePort is < 1 or > 65535))
                throw new InvalidDataException("开发板未确认所选音频通道。");
            if (requestedBoardPort is > 0 && next.SourcePort != requestedBoardPort) throw new NotSupportedException("开发板未确认指定的播放 UDP 端口，请更新配套固件。");
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            byte[] probe = AudioCodec.Probe(next);
            Volatile.Write(ref pendingProbe, probe); Volatile.Write(ref probeReceived, completion); Volatile.Write(ref descriptor, next);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
            if (bluetooth is not null)
                await BluetoothAudioFrames.ProbeAsync(bluetooth,probe,completion.Task,linked.Token).ConfigureAwait(false);
            else
                await AudioProbe.VerifyAsync(udp, new IPEndPoint(IPAddress.Parse(control.Address), next.SourcePort), probe, linked.Token, completion.Task).ConfigureAwait(false);
            await control.RequestAudioAsync("STREAM_START", new { stream_id = next.StreamId, epoch = next.Epoch }, ct: linked.Token).ConfigureAwait(false);
            Interlocked.Exchange(ref lastStreamConfirmation, System.Diagnostics.Stopwatch.GetTimestamp());
            generation = observedGeneration; haveSequence = false; Ended = false;
            State = "WAITING_USB"; // Only receipt of a current-epoch audio packet establishes RUNNING.
            recovering = false; FormatChanged?.Invoke(actual);
        }
        finally { Volatile.Write(ref pendingProbe, null); Volatile.Write(ref probeReceived, null); negotiation.Release(); }
    }
    void PublishDecoded(AudioPacket packet)
    {
        int bytes = packet.Format.BytesPerSample;
        for (int i = 0; i < packet.Pcm.Length; i += bytes)
        {
            long sample = Math.Abs((long)PcmCodec.ReadSigned(packet.Pcm.AsSpan(i), packet.Format.Bits)); bool left = i % packet.Format.BytesPerFrame == 0;
            if (sample != 0) { NonzeroSamples++; if (left) LeftNonzero++; else RightNonzero++; }
            Peak = Math.Max(Peak, sample); if (left) LeftPeak = Math.Max(LeftPeak, sample); else RightPeak = Math.Max(RightPeak, sample);
        }
        Packet?.Invoke(packet);
    }

    void ReceiveLoop()
    {
        using var scheduling=new AudioReceiveScheduling();
        receiveThreadId=Environment.CurrentManagedThreadId;receiveMmcss=scheduling.Registered;receiveMmcssError=scheduling.Error;
        lastGcPauseTicks=GC.GetTotalPauseDuration().Ticks;lastGc0=GC.CollectionCount(0);lastGc1=GC.CollectionCount(1);lastGc2=GC.CollectionCount(2);
        var sbc = new SbcReceiveQueue(PublishDecoded,ordered:IsBluetooth);
        long previousProcessingTicks=0,previousProcessingEnded=0;
        try
        {
            if (bluetooth is not null)
            {
                ReceiveBluetooth(bluetooth, sbc);
                return;
            }
            var receiveBuffer = new byte[65536];
            var sender = new SocketAddress(AddressFamily.InterNetwork);
            IPAddress boardAddress = IPAddress.Parse(control.Address);
            IPEndPoint? repairEndpoint = null;
            void DeliverBundle(ReadOnlySpan<byte> raw)
            {
                Span<int> lengths = stackalloc int[4];
                int count = AudioCodec.SplitBundle(raw,lengths);
                for (int i=0, offset=6; i<count; offset+=lengths[i++])
                    ProcessAudioPacket(raw.Slice(offset,lengths[i]),Descriptor!,sbc);
            }
            var repairQueue = new WirelessAudioRepair(DeliverBundle,bytes=>udp.Send(bytes,bytes.Length,repairEndpoint!),repairBufferMs,indexedPlayback);
            wirelessRepair = repairQueue;
            SocketAddress? expectedSender = null;
            int expectedPort = 0;
            while (!stop.IsCancellationRequested)
            {
                if (repairQueue.Waiting && Descriptor is {} repairStream)
                {
                    try { repairQueue.Service(repairStream); } catch (InvalidDataException) { Interlocked.Increment(ref Invalid); }
                    if (repairQueue.Waiting && !udp.Client.Poll(3000,SelectMode.SelectRead)) continue;
                }
                if (sbc.Pending && Descriptor is {} current)
                {
                    sbc.DiscardIfNewStream(current);
                    if (sbc.Pending && !udp.Client.Poll(sbc.RemainingMicroseconds,SelectMode.SelectRead))
                        sbc.FlushExpired();
                }
                int length;
                long receiveStarted=System.Diagnostics.Stopwatch.GetTimestamp();
                try{length=udp.Client.ReceiveFrom(receiveBuffer, SocketFlags.None, sender);}
                catch(SocketException error)when(error.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock){continue;}
                long receiveReturned=System.Diagnostics.Stopwatch.GetTimestamp();
                ReadOnlySpan<byte> raw = receiveBuffer.AsSpan(0, length);
                var active = Descriptor;
                if (active is null) continue;
                try
                {
                    if (expectedPort != active.SourcePort)
                    {
                        expectedPort = active.SourcePort;
                        repairEndpoint = new IPEndPoint(boardAddress, expectedPort);
                        expectedSender = repairEndpoint.Serialize();
                    }
                    // sockaddr_in's first eight bytes contain family, port and IPv4.
                    if (!sender.Buffer.Span[..8].SequenceEqual(expectedSender!.Buffer.Span[..8]))
                        throw new InvalidDataException("Wrong audio endpoint.");
                    var probe = Volatile.Read(ref pendingProbe);
                    if (probe is not null && raw.SequenceEqual(probe)) { Volatile.Read(ref probeReceived)?.TrySetResult(); continue; }
                    // P4 was captured immediately on socket return. The sole
                    // reader only validates/completes a pending exchange here;
                    // fitting and JSON/logging run outside the audio thread.
                    if(ClockObservationProtocol.IsClockPacket(raw)){ReceiveClockReply(raw,(ulong)receiveReturned);continue;}
                    long delivered=receiveReturned,pause=GC.GetTotalPauseDuration().Ticks;
                    int gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2);
                    if(lastDatagramAt!=0)
                    {
                        long gap=delivered-lastDatagramAt;
                        if(gap>Interlocked.Read(ref maximumDeliveryGapTicks))Interlocked.Exchange(ref maximumDeliveryGapTicks,gap);
                        double gapMs=gap*1000d/System.Diagnostics.Stopwatch.Frequency;
                        if(gapMs>=20)
                        {
                            // Only anomalous gaps query queued socket bytes. A
                            // queued burst alone cannot distinguish NIC batching
                            // from thread scheduling; align these QPC values to
                            // kernel ingress/ReadyThread evidence before attribution.
                            int available=-1;try{available=udp.Available;}catch(SocketException){}catch(ObjectDisposedException){}
                            long slot=Interlocked.Increment(ref receiveGapCount)-1;
                            Volatile.Write(ref receiveGaps[(int)(slot%receiveGaps.Length)],new ReceiveGapEvent(System.Diagnostics.Stopwatch.GetElapsedTime(createdAt,delivered).TotalMilliseconds,gapMs,TimeSpan.FromTicks(pause-lastGcPauseTicks).TotalMilliseconds,gc0-lastGc0,gc1-lastGc1,gc2-lastGc2,delivered,receiveStarted,previousProcessingTicks*1000d/System.Diagnostics.Stopwatch.Frequency,previousProcessingEnded==0?0:Math.Max(0,receiveStarted-previousProcessingEnded)*1000d/System.Diagnostics.Stopwatch.Frequency,(receiveReturned-receiveStarted)*1000d/System.Diagnostics.Stopwatch.Frequency,available));
                        }
                    }
                    lastDatagramAt=delivered;lastGcPauseTicks=pause;lastGc0=gc0;lastGc1=gc1;lastGc2=gc2;
                    Interlocked.Increment(ref Received);
                    if (recovering) { Interlocked.Increment(ref StalePackets); continue; }
                    if (raw.StartsWith("UABM"u8))
                    {
                        if (!active.BundleEnabled) throw new InvalidDataException("Unnegotiated wireless audio bundle");
                        if (active.RepairEnabled) repairQueue.Push(raw,active);
                        else DeliverBundle(raw);
                    }
                    else ProcessAudioPacket(raw, active, sbc,repairEndpoint);
                }
                catch (InvalidDataException) { Interlocked.Increment(ref Invalid); }
                finally
                {
                    // Includes validation, decode/FEC, peak counters and packet
                    // subscribers. It excludes the next blocking Receive call.
                    previousProcessingEnded=System.Diagnostics.Stopwatch.GetTimestamp();previousProcessingTicks=previousProcessingEnded-receiveReturned;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
        catch (IOException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { Fault = error.Message; State = "FAULT"; stop.Cancel(); }
    }
    void ReceiveBluetooth(Stream channel, SbcReceiveQueue sbc)
    {
        var reader=new BluetoothAudioFrames();
        while(!stop.IsCancellationRequested)
        {
            var packet=reader.Read(channel);
            if(Volatile.Read(ref pendingProbe) is {} probe && packet.SequenceEqual(probe))
            {
                Volatile.Read(ref probeReceived)?.TrySetResult();
                continue;
            }
            var active=Descriptor;
            if(active is null || recovering){Interlocked.Increment(ref StalePackets);continue;}
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if(lastDatagramAt!=0 && now-lastDatagramAt>maximumDeliveryGapTicks)
                Interlocked.Exchange(ref maximumDeliveryGapTicks,now-lastDatagramAt);
            lastDatagramAt=now;
            Interlocked.Increment(ref Received);
            try { ProcessAudioPacket(packet,active,sbc); }
            catch(InvalidDataException){Interlocked.Increment(ref Invalid);}
        }
    }
    // Send a bounded request from the same verified UDP endpoint. The indexed
    // PCM ring accepts later packets immediately and can fill a hole until
    // the render deadline. A failed request must never stop live audio.
    void RequestWiredRepair(StreamDescriptor stream,IPEndPoint endpoint,uint sequence,int missing)
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        if(lastWiredRequest!=0 && System.Diagnostics.Stopwatch.GetElapsedTime(lastWiredRequest,now).TotalMilliseconds<8)return;
        lastWiredRequest=now;
        "UABR"u8.CopyTo(wiredNack);
        wiredNack[4]=1;
        wiredNack[5]=(byte)Math.Min(missing,12);
        Wire.Write32(wiredNack,8,stream.StreamId);
        Wire.Write32(wiredNack,12,stream.Epoch);
        Wire.Write32(wiredNack,16,unchecked(sequence-wiredNack[5]));
        Wire.Write64(wiredNack,20,stream.Token);
        try{
            udp.Send(wiredNack,wiredNack.Length,endpoint);
            Interlocked.Increment(ref wiredRepairRequests);
        }
        catch(SocketException){Interlocked.Increment(ref wiredRepairErrors);}
    }
    void ProcessAudioPacket(ReadOnlySpan<byte> raw, StreamDescriptor active, SbcReceiveQueue sbc,IPEndPoint? endpoint=null)
    {
        // Explicit bench-only erasure, before FEC. It is disabled in normal playback and reported separately.
        bool parity=AudioFec.IsParity(raw);AudioPacket? repair=null;
        long decodeAt=System.Diagnostics.Stopwatch.GetTimestamp();
        AudioPacket? primary=parity?null:AudioCodec.Parse(raw,active,deferSbc:true);
        if(diagnosticDropEvery>0 && primary is { Flags: 0 } && primary.Sequence%(uint)diagnosticDropEvery==1){Interlocked.Increment(ref injectedLossPackets);return;}
        if(primary is not null){if(primary.SbcFrame is null)decodeTiming.Record(System.Diagnostics.Stopwatch.GetTimestamp()-decodeAt);Interlocked.Add(ref transportBytes,raw.Length);Interlocked.Add(ref decodedPcmBytes,primary.Frames*primary.Format.BytesPerFrame);}
        // FEC retains source bytes across receives. Packet.Pcm already
        // owns its decoded samples, including when a subscriber keeps it.
        if(active.FecEnabled)
        {
            try { repair=fec.ObserveValidated(raw,active); }
            // Early parity may prove corrupt only when the third primary
            // arrives. It must not discard that already validated primary.
            catch (InvalidDataException) when (primary is not null) { Interlocked.Increment(ref Invalid); }
        }
        else if(parity)throw new InvalidDataException("Unnegotiated FEC packet");
        // A reconstructed packet has already been decoded and checked against
        // the same epoch as the datagram that completed its group.
        uint epoch = Wire.Read32(raw,12);
        for(int pass=0;pass<2;pass++)
        {
            var packet = pass==0 ? primary : repair;
            if (packet is null) continue;
            if ((packet.Flags & 4) != 0) { Ended = true; MarkRecovery("end_packet", true); continue; }
            if ((packet.Flags & 8) != 0) continue;
            bool timelineChanged=active.FollowUsb && epoch!=active.Epoch;
            if (timelineChanged)
            {
                generation = epoch;
                bool formatChanged = packet.Format != active.Format;
                active = active with { Epoch = generation, NegotiatedFormat = packet.Format, PacketFrames = active.Codec.PacketFrames(packet.Format) };
                Volatile.Write(ref descriptor, active);
                Interlocked.Increment(ref UsbTimelineChanges);
                if (formatChanged) FormatChanged?.Invoke(packet.Format);
            }
            if (haveSequence)
            {
                int distance = unchecked((int)(packet.Sequence - highestSequence));
                if(distance>1 && active.WiredRepairEnabled && !timelineChanged && endpoint!=null && packet.Flags==0)
                    RequestWiredRepair(active,endpoint,packet.Sequence,distance-1);
                if (distance > 1){Interlocked.Add(ref SequenceGapPackets, distance - 1);long slot=Interlocked.Increment(ref gapEventCount)-1;Volatile.Write(ref gapEvents[(int)(slot%gapEvents.Length)],new SequenceGapEvent(unchecked(highestSequence+1),(uint)(distance-1),packet.Sequence,packet.SampleIndex,System.Diagnostics.Stopwatch.GetElapsedTime(createdAt).TotalMilliseconds));}
                if (distance <= 0) Interlocked.Increment(ref ReorderedPackets);
                else highestSequence = packet.Sequence;
            }
            else { haveSequence = true; highestSequence = packet.Sequence; }
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long recoveryFrom = Interlocked.Exchange(ref recoveryOrigin, 0);
            if (recoveryFrom != 0)
            {
                LastRecoveryGapMs = System.Diagnostics.Stopwatch.GetElapsedTime(recoveryFrom, now).TotalMilliseconds;
                MaximumRecoveryGapMs = Math.Max(MaximumRecoveryGapMs, LastRecoveryGapMs);
            }
            Interlocked.Exchange(ref lastAudioTimestamp, now);
            Interlocked.Increment(ref Accepted); State = "RUNNING";
            if(packet.SbcFrame is null) PublishDecoded(packet);
            else
            {
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                sbc.Push(packet,active.SbcBitpool);
                decodeTiming.Record(System.Diagnostics.Stopwatch.GetTimestamp()-began);
            }
        }
    }

    void MarkRecovery(string reason, bool wake)
    {
        if (!recovering)
        {
            long previous = Interlocked.Read(ref lastAudioTimestamp);
            if (previous != 0) Interlocked.CompareExchange(ref recoveryOrigin, previous, 0);
        }
        recovering = true; State = "RECOVERING"; RecoveryReason = reason;
        if (wake && recoverySignal.CurrentCount == 0) try { recoverySignal.Release(); } catch (SemaphoreFullException) { }
    }
    async Task KeepAlive()
    {
        int failures = 0, silenceIntervalMs = 100;
        long nextKeepalive = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency;
        long nextSilenceProbe = 0, lastObservedAudio = 0;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await recoverySignal.WaitAsync(TimeSpan.FromMilliseconds(10), stop.Token).ConfigureAwait(false);
                long now = System.Diagnostics.Stopwatch.GetTimestamp(), lastAudio = Interlocked.Read(ref lastAudioTimestamp);
                if (lastAudio != lastObservedAudio) { lastObservedAudio = lastAudio; nextSilenceProbe = 0; silenceIntervalMs = 100; }
                bool silenceProbe = !IsBluetooth && !recovering && State == "RUNNING" && lastAudio != 0 &&
                    now >= nextSilenceProbe && System.Diagnostics.Stopwatch.GetElapsedTime(lastAudio, now).TotalMilliseconds >=
                    (Descriptor?.RepairEnabled == true ? Math.Max(100,repairBufferMs) : 40) && udp.Available == 0;
                if (!recovering && !silenceProbe && now < nextKeepalive) continue;
                try
                {
                    // Persistent subscriptions survive USB pauses; legacy firmware still
                    // invalidates them. KEEPALIVE detects actual subscription loss without
                    // serializing full GET_INFO responses on the audio receive path.
                    if (recovering) { await NegotiateAsync(stop.Token).ConfigureAwait(false); FormatRecoveries++; }
                    else
                    {
                        if (silenceProbe) Interlocked.Increment(ref SilenceProbes);
                        await control.RequestAudioAsync("STREAM_KEEPALIVE", new { stream_id = Descriptor!.StreamId }, ct: stop.Token).ConfigureAwait(false);
                        Interlocked.Exchange(ref lastStreamConfirmation, System.Diagnostics.Stopwatch.GetTimestamp());
                        // A delayed Wi-Fi/UDP burst does not invalidate an otherwise live
                        // stream. Preserve its epoch and buffer instead of calling PREPARE.
                        if (silenceProbe)
                        {
                            Interlocked.Increment(ref ValidStreamGapProbes);
                            // Back off only during one uninterrupted, confirmed
                            // pause. New audio re-arms the fast gap check above.
                            nextSilenceProbe = System.Diagnostics.Stopwatch.GetTimestamp() +
                                System.Diagnostics.Stopwatch.Frequency * silenceIntervalMs / 1000;
                            silenceIntervalMs = Math.Min(1000, silenceIntervalMs * 2);
                        }
                    }
                    failures = 0;
                    nextKeepalive = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency;
                }
                catch (ControlRequestExpiredException) when (control.IsConnected)
                {
                    // A request expired before transmission. The stream and control framing are still valid.
                    nextKeepalive = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 10;
                    nextSilenceProbe = nextKeepalive;
                    await Task.Delay(100,stop.Token).ConfigureAwait(false);
                }
                catch (DeviceException error) when (error.Code == "SBC_RATE_UNSUPPORTED")
                {
                    recovering = true; State = "WAITING_SBC_SAMPLE_RATE"; failures = 0;
                    await Task.Delay(500,stop.Token).ConfigureAwait(false);
                }
                catch (DeviceException error) when (error.Code == "USB_EMULATION_STOPPED")
                { recovering = true; State = "WAITING_USB_EMULATION"; failures = 0; await Task.Delay(250, stop.Token).ConfigureAwait(false); }
                catch (DeviceException error) when (error.Code is "STREAM_NOT_FOUND" or "WAITING_USB" or "UNSUPPORTED_FORMAT" or "USB_EMULATION_TRANSITION_BUSY" or "USB_EMULATION_STOPPED")
                { if (silenceProbe && error.Code == "STREAM_NOT_FOUND") FastRecoveries++; MarkRecovery(error.Code, false); if (++failures > 10) throw; if (error.Code != "STREAM_NOT_FOUND") await Task.Delay(100, stop.Token).ConfigureAwait(false); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { Fault = error.Message; State = "FAULT"; stop.Cancel(); }
    }
    public object Statistics() => new { state = State, ended = Ended, recovering, fault = Fault, format = Descriptor?.Format, source_generation = generation,stream_id=Descriptor?.StreamId,epoch=Descriptor?.Epoch,
        timed_pcm_2ms=Descriptor?.TimedPcm??false,send_interval_ms=SendIntervalMs,
        audio_bundle_v1=Descriptor?.BundleEnabled??false, wifi_media_streaming=wifiPlaybackMode is not null,
        audio_repair_v1=Descriptor?.RepairEnabled??false,repair_requests=RepairRequests,
        wired_repair_v1=Descriptor?.WiredRepairEnabled??false,wired_repair_requests=Interlocked.Read(ref wiredRepairRequests),
        wired_repair_errors=Interlocked.Read(ref wiredRepairErrors),
        gaps_filled_before_decode=wirelessRepair?.FilledGaps??0,late_repairs_delivered=wirelessRepair?.LateRepairsDelivered??0,repair_expirations=wirelessRepair?.Expirations??0,
        transport_codec=(Descriptor?.Codec??AudioTransportCodec.Pcm).WireName(),sbc_bitpool=Descriptor?.Codec==AudioTransportCodec.Sbc?(int?)sbcBitpool:null,transport_audio_bytes=Interlocked.Read(ref transportBytes),decoded_pcm_bytes=Interlocked.Read(ref decodedPcmBytes),decode_timing=decodeTiming.Snapshot(),
        audio_transport=IsBluetooth?"rfcomm":"udp",receive_worker=IsBluetooth?"dedicated_rfcomm":"dedicated_blocking_socket",receive_thread_id=receiveThreadId,receive_thread_alive=receiveThread?.IsAlive==true,receive_mmcss_registered=receiveMmcss,receive_mmcss_error=receiveMmcssError,receive_origin_timestamp=createdAt,clock_frequency=System.Diagnostics.Stopwatch.Frequency,receive_gap_timing_scope=IsBluetooth?"QPC after RFCOMM frame read. UDP gap diagnostics unavailable.":"QPC Timestamp is immediately after UDP Receive; PreviousProcessingMs includes the preceding packet subscriber; ReceiveCallMs includes socket wait and scheduling while inside Receive; BeforeReceiveMs includes intervening timeouts; SocketAvailableBytes is sampled only on a >=20ms gap (-1 if unavailable)",
        maximum_inter_datagram_gap_ms=Interlocked.Read(ref maximumDeliveryGapTicks)*1000d/System.Diagnostics.Stopwatch.Frequency,receive_gap_events=receiveGaps.Where(x=>x is not null).ToArray(),gc_total_pause_ms=GC.GetTotalPauseDuration().TotalMilliseconds,
        format_recoveries = FormatRecoveries, fast_recoveries = FastRecoveries, usb_timeline_changes = UsbTimelineChanges, follow_usb = Descriptor?.FollowUsb, recovery_reason = RecoveryReason,
        last_audio_age_ms = LastAudioAgeMs, silence_probes = SilenceProbes, valid_stream_gap_probes = ValidStreamGapProbes,
        last_recovery_gap_ms = LastRecoveryGapMs, maximum_recovery_gap_ms = MaximumRecoveryGapMs,
        stale_packets = StalePackets, reordered_packets = ReorderedPackets,
        diagnostic_drop_every=diagnosticDropEvery,injected_loss_packets=Interlocked.Read(ref injectedLossPackets),fec_mode=Descriptor?.FecEnabled==true?"xor4":"none",fec_repaired_packets=fec.Repairs,fec_parity_packets=fec.ParityPackets,fec_expired_groups=fec.ExpiredGroups,receive_socket_buffer_bytes=receiveBufferBytes,observed_sequence_gap_events=GapSnapshot(),observed_sequence_gap_packets = SequenceGapPackets, received_datagrams = Received, accepted_audio_packets = Accepted,
        invalid_packets = Invalid, nonzero_samples = NonzeroSamples, peak = Peak, left_nonzero = LeftNonzero,
        right_nonzero = RightNonzero, left_peak = LeftPeak, right_peak = RightPeak };
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel(); udpSocket?.Dispose(); bluetooth?.Dispose();
        if (loop is not null) try { await loop.ConfigureAwait(false); } catch (ObjectDisposedException) { }
        if (keepalive is not null) await keepalive.ConfigureAwait(false);
        if(clockWorker is not null)await clockWorker.ConfigureAwait(false);
        if (preparedStreamId is {} streamId) try { await control.RequestAsync("STREAM_STOP", new { stream_id = streamId }).ConfigureAwait(false); } catch { }
        wifiPlaybackMode?.Dispose();wifiPlaybackMode=null;
        State = "STOPPED"; stop.Dispose(); negotiation.Dispose(); recoverySignal.Dispose();
    }
}





