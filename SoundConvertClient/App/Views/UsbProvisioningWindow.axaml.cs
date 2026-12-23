using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SoundConvertClient.Runtime.Provisioning;
using UsbAudioBridge.Provisioning;

namespace SoundConvertClient.Views;

public partial class UsbProvisioningWindow : Window
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource lifetime = new();
    UsbProvisioningTransport? transport;
    ProvisioningClient? client;
    string revision = "", transaction = "", serial = "", deviceId = "", expectedTransaction = "";
    bool busy, polling, saving, closed;
    public bool IsSaving => saving;
    readonly List<(string Name, string Hex,string Display)> networks = [];
    public UsbProvisioningWindow()
    {
        InitializeComponent();
        timer.Tick += async (_, _) => await PollAsync();
        Opened += (_, _) => Refresh();
        Closing += (_, e) => { if (saving) { e.Cancel = true; SetStatus("正在保存", "请等待重连查询完成后关闭。", "pending"); } };
        Closed += async (_, _) => { closed = true; timer.Stop(); lifetime.Cancel(); if (transport is not null) await transport.DisposeAsync(); lifetime.Dispose(); };
    }
    void Refresh()
    {
        var devices = UsbProvisioningTransport.FindDevices(); Devices.ItemsSource = devices;
        if (devices.Count == 1) Devices.SelectedIndex = 0;
        if (devices.Count == 0) SetStatus("未发现维护设备", "请使用 USB 数据线，并确认开发板已进入维护模式。");
    }
    static string NetworkState(string? state)=>state switch{"ASSOCIATING"=>"正在关联 Wi-Fi","ADDRESSING"=>"正在获取并检查 IP 地址","READY"=>"网络就绪","BACKOFF"=>"等待重试","UNCONFIGURED"=>"尚未配置 Wi-Fi","FAULT"=>"无线驱动异常",_=>state??"未知状态"};
    static string NetworkError(string? error)=>error switch{"OK"=>"","AUTH_FAILED"=>"密码验证失败","AP_NOT_FOUND"=>"未找到网络","DHCP_TIMEOUT"=>"获取 IP 地址超时","IP_CONFLICT"=>"IP 地址冲突","TRANSACTION_EXPIRED"=>"确认超时，已回滚","USB_DISCONNECTED"=>"USB 连接已断开","REMOVE_MAINTENANCE_JUMPER"=>"请先移除 GPIO2 到 GND 的维护跳线，再退出配网。",_=>error??""};
    void SetStatus(string stage, string message, string state = "")
    {
        Stage.Text = stage;
        Status.Text = message;
        StatusCard.Classes.Set("pending", state=="pending");
        StatusCard.Classes.Set("done", state=="done");
        StatusCard.Classes.Set("error", state=="error");
    }
    void Buttons()
    {
        bool connected = client is not null && !busy && !saving;
        ConnectButton.IsEnabled = !busy && !saving;
        ScanButton.IsEnabled = TestButton.IsEnabled = ForgetButton.IsEnabled = connected && transaction.Length == 0;
        RollbackButton.IsEnabled = connected && transaction.Length != 0;
        ExitButton.IsEnabled = connected && transaction.Length == 0;
        if (!connected) SaveButton.IsEnabled = false;
        Working.IsVisible = busy || saving;
    }
    async Task Run(Func<Task> action)
    {
        if (busy || saving) return; busy = true; Buttons();
        try { while(polling) await Task.Delay(20,lifetime.Token); await action(); }
        catch (Exception e) when (e is not OperationCanceledException) { SetStatus("操作未完成", NetworkError(e.Message), "error"); }
        catch (OperationCanceledException) { }
        finally { busy = false; if (!closed) Buttons(); }
    }
    async Task ConnectAsync(UsbProvisioningDevice device)
    {
        if (transport is not null) await transport.DisposeAsync(); client = null;
        transport = new(device.Port); var connected = new ProvisioningClient(transport); var hello = await connected.HelloAsync(lifetime.Token);
        if (deviceId.Length != 0 && saving && connected.DeviceId != deviceId) throw new IOException("重新枚举的设备标识不匹配。");
        client = connected; serial = device.Serial; deviceId = connected.DeviceId;
        Identity.Text = $"RP2350B-Plus-W · {hello.GetProperty("firmware_version").GetString()} · {deviceId}";
        var config = await client.CommandAsync("GET_NETWORK_CONFIG", ct: lifetime.Token); revision = config.GetProperty("revision").GetString()!;
        if (!saving)
        {
            Ssid.Text = config.TryGetProperty("ssid", out var ssid) ? ssid.GetString() : "";
            string country = config.GetProperty("country").GetString() ?? "CN";
            Country.SelectedIndex = Array.IndexOf(new[] { "CN", "US", "GB", "DE", "JP" }, country) is var index && index >= 0 ? index : 0;
            Password.Text = ""; Security.SelectedIndex = config.GetProperty("security").GetString() == "open" ? 1 : 0;
        }
        timer.Start();
    }
    async void ConnectClicked(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (Devices.SelectedItem is not UsbProvisioningDevice device) throw new IOException("请先选择维护设备。");
        transaction = ""; await ConnectAsync(device); SetStatus("已连接维护模式", $"配置版本 {revision}；可以扫描或测试新的网络。", "done");
    });
    void RefreshClicked(object? sender, RoutedEventArgs e) { if (!busy && !saving) Refresh(); }
    async void ScanClicked(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        SetStatus("扫描中", "正在扫描 2.4 GHz 网络…"); await client!.CommandAsync("WIFI_SCAN_START", ct: lifetime.Token);
        networks.Clear(); int cursor = 0; var until = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(300, lifetime.Token);
            var result = await client.CommandAsync("WIFI_SCAN_RESULTS", new() { ["cursor"] = cursor }, lifetime.Token);
            foreach (var item in result.GetProperty("items").EnumerateArray())
            {
                var hex = item.GetProperty("ssid_hex").GetString()!; var name = Encoding.UTF8.GetString(Convert.FromHexString(hex));
                networks.Add((name, hex, $"{(name.Length==0?"隐藏 SSID":name)} · {item.GetProperty("rssi").GetInt32()} dBm · 信道 {item.GetProperty("channel").GetInt32()} · {(item.GetProperty("auth").GetInt32()==0?"开放":"加密")}"));
            }
            int next = result.GetProperty("next_cursor").GetInt32(); bool done = result.GetProperty("done").GetBoolean();
            if (done && next == cursor) break; cursor = next;
        }
        Networks.ItemsSource = networks.Select(x => x.Display).ToArray();
        SetStatus("扫描完成", $"发现 {networks.Count} 个网络；可手动输入隐藏网络。", "done");
    });
    void NetworkSelected(object? sender, SelectionChangedEventArgs e) { if (Networks.SelectedIndex >= 0 && Networks.SelectedIndex < networks.Count) Ssid.Text = networks[Networks.SelectedIndex].Name; }
    async void TestClicked(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        var selected = Networks.SelectedIndex;
        Dictionary<string, object?> candidate = new() { ["transport"] = "wifi", ["security"] = Security.SelectedIndex == 1 ? "open" : "wpa2_psk", ["password"] = Security.SelectedIndex == 1 ? "" : Password.Text ?? "", ["country"] = ((ComboBoxItem)Country.SelectedItem!).Content?.ToString(), ["ipv4"] = new { mode = "dhcp" } };
        if (selected >= 0 && selected < networks.Count && Ssid.Text == networks[selected].Name) candidate["ssid_hex"] = networks[selected].Hex; else candidate["ssid"] = Ssid.Text ?? "";
        var prepared = await client!.CommandAsync("PREPARE_NETWORK_CONFIG", new() { ["base_revision"] = revision, ["candidate"] = candidate }, lifetime.Token);
        Password.Text = ""; candidate.Clear(); transaction = prepared.GetProperty("transaction_id").GetString()!;
        await client.CommandAsync("APPLY_NETWORK_CONFIG", new() { ["transaction_id"] = transaction }, lifetime.Token);
        SetStatus("正在测试连接", "候选配置仅在内存；关联和地址获取成功后才能保存。", "pending");
    });
    async Task PollAsync()
    {
        if (client is null || busy || saving || polling || closed) return; polling = true;
        try
        {
            var op = await client.CommandAsync("GET_OPERATION", ct: lifetime.Token); var stage = op.GetProperty("stage").GetString();
            SaveButton.IsEnabled = stage == "WAIT_CONFIRM" && transaction.Length != 0;
            if (stage == "WAIT_CONFIRM") SetStatus("试连成功，等待保存", $"IP {op.GetProperty("ip").GetString()} · 剩余 {op.GetProperty("remaining_ms").GetString()} ms", "done");
            else if (transaction.Length != 0)
            {
                SetStatus(stage == "ROLLED_BACK" ? "已恢复原配置" : "正在连接", $"{NetworkState(op.GetProperty("network_stage").GetString())} · {NetworkError(op.GetProperty("error").GetString())}", stage == "ROLLED_BACK" ? "error" : "pending");
                if (stage == "ROLLED_BACK") { transaction = ""; Buttons(); }
            }
        }
        catch (Exception e) { if (!closed) { SaveButton.IsEnabled = false; SetStatus("连接中断", NetworkError(e.Message), "error"); } }
        finally { polling = false; }
    }
    async Task SaveAndReconnectAsync(bool forget)
    {
        saving = true; Buttons(); SetStatus("正在保存", "开发板将短暂断开 USB，正在等待已保存配置的查询结果…", "pending");
        try
        {
            try
            {
            if(forget)expectedTransaction="";else expectedTransaction=transaction;
            if (forget) { await client!.CommandAsync("FORGET_WIFI", new() { ["base_revision"] = revision, ["confirm"] = true }, lifetime.Token); expectedTransaction = ""; }
            else { expectedTransaction = transaction; await client!.CommandAsync("CONFIRM_NETWORK_CONFIG", new() { ["transaction_id"] = transaction }, lifetime.Token); }
            }
            catch(Exception e) when(e is IOException or TimeoutException) { /* commit result is unknown: query the same transaction */ }
            var until = DateTime.UtcNow.AddSeconds(15); bool saved = false;
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(700, lifetime.Token);
                try
                {
                    var device = UsbProvisioningTransport.FindDevices().FirstOrDefault(x => x.Serial == serial);
                    if (device is null) continue; await ConnectAsync(device);
                    var config = await client!.CommandAsync("GET_NETWORK_CONFIG", ct: lifetime.Token);
                    saved = forget ? !config.GetProperty("password_set").GetBoolean() && config.GetProperty("ssid_hex").GetString() == "" && !config.GetProperty("forget_pending").GetBoolean() : config.GetProperty("last_transaction_id").GetString() == expectedTransaction;
                    if (saved) break;
                }
                catch (Exception) when (!lifetime.IsCancellationRequested) { }
            }
            if (!saved) throw new TimeoutException("保存结果尚未确认。请重新连接并查询配置版本；不要重复创建保存事务。");
            transaction = ""; Password.Text = ""; SetStatus(forget ? "Wi-Fi 凭据已清除" : "保存成功", $"已查询确认配置版本 {revision}。" + (forget ? "" : "可退出配网并移除 GPIO2 跳线。"), "done");
        }
        finally { saving = false; Buttons(); SaveButton.IsEnabled = false; }
    }
    async void SaveClicked(object? sender, RoutedEventArgs e) => await Run(async () => await SaveAndReconnectAsync(false));
    async void ForgetClicked(object? sender, RoutedEventArgs e) => await Run(async () => { if (ForgetConfirmed.IsChecked != true) throw new InvalidOperationException("请先勾选清除 Wi-Fi 凭据。"); await SaveAndReconnectAsync(true); });
    async void RollbackClicked(object? sender, RoutedEventArgs e) => await Run(async () => { await client!.CommandAsync("ROLLBACK_NETWORK_CONFIG", new() { ["transaction_id"] = transaction }, lifetime.Token); transaction = ""; SaveButton.IsEnabled = false; SetStatus("已取消试连", "原配置已恢复。"); });
    async void ExitClicked(object? sender, RoutedEventArgs e) => await Run(async () => { await client!.CommandAsync("EXIT_MAINTENANCE", ct: lifetime.Token); SetStatus("开发板正在重启", "请移除维护跳线，再连接音频主机。", "done"); timer.Stop(); client = null; });
    void CloseClicked(object? sender, RoutedEventArgs e) => Close();
}
