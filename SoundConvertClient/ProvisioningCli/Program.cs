using System.Text;
using System.Text.Json;
using SoundConvertClient.Runtime.Provisioning;
using UsbAudioBridge.Provisioning;

Console.OutputEncoding = Encoding.UTF8;
try
{
    if (args.Length == 0 || args[0] == "list")
    {
        foreach (var device in UsbProvisioningTransport.FindDevices()) Console.WriteLine(device.DisplayName);
        return 0;
    }
    if (args.Length != 2 || args[0] != "--port") throw new ArgumentException("用法：list 或 --port COMx；连接后从标准输入逐行读取 JSON 命令。密码请勿放入命令行参数或文件。");
    await using var transport = new UsbProvisioningTransport(args[1]);
    var client = new ProvisioningClient(transport);
    Console.WriteLine(await client.HelloAsync());
    Console.WriteLine("输入 configure 进行隐藏密码交互配网，或逐行输入 JSON 命令；exit 结束。仅输出设备脱敏响应。");
    while (Console.ReadLine() is { } line && line != "exit")
    {
        if(line=="configure")
        {
            Console.Write("SSID：");string ssid=Console.ReadLine()??"";
            Console.Write("国家码（CN/US/GB/DE/JP，默认 CN）：");string country=Console.ReadLine()??"";if(country.Length==0)country="CN";
            Console.Write("WPA2 密码：");var password=new StringBuilder();
            while(true){var key=Console.ReadKey(true);if(key.Key==ConsoleKey.Enter)break;if(key.Key==ConsoleKey.Backspace){if(password.Length>0)password.Length--;}else if(!char.IsControl(key.KeyChar))password.Append(key.KeyChar);}Console.WriteLine();
            var config=await client.CommandAsync("GET_NETWORK_CONFIG");
            var prepared=await client.CommandAsync("PREPARE_NETWORK_CONFIG",new(){["base_revision"]=config.GetProperty("revision").GetString(),["candidate"]=new{transport="wifi",ssid,security="wpa2_psk",password=password.ToString(),country,ipv4=new{mode="dhcp"}}});password.Clear();
            string tid=prepared.GetProperty("transaction_id").GetString()!;
            await client.CommandAsync("APPLY_NETWORK_CONFIG",new(){["transaction_id"]=tid});
            var until=DateTime.UtcNow.AddSeconds(120);bool ready=false;
            while(DateTime.UtcNow<until){await Task.Delay(1000);var operation=await client.CommandAsync("GET_OPERATION");Console.WriteLine(operation);if(operation.GetProperty("stage").GetString()=="WAIT_CONFIRM"){ready=true;break;}if(operation.GetProperty("stage").GetString()=="ROLLED_BACK")break;}
            if(ready){Console.Write("输入 save 保存，其他输入回滚：");if(Console.ReadLine()=="save"){Console.WriteLine(await client.CommandAsync("CONFIRM_NETWORK_CONFIG",new(){["transaction_id"]=tid}));Console.WriteLine("USB 将重新枚举。重新运行工具，查询 GET_NETWORK_CONFIG 的 last_transaction_id 与 revision 确认结果。");break;}}
            Console.WriteLine(await client.CommandAsync("ROLLBACK_NETWORK_CONFIG",new(){["transaction_id"]=tid}));continue;
        }
        using var doc = JsonDocument.Parse(line);
        var fields = JsonSerializer.Deserialize<Dictionary<string, object?>>(line)!;
        var op = doc.RootElement.GetProperty("op").GetString()!; fields.Remove("op");
        try { Console.WriteLine(await client.CommandAsync(op, fields)); }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException) { Console.Error.WriteLine(e.Message); }
    }
    return 0;
}
catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
