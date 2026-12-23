# Windows 托盘与窗口回归检查

从仓库根目录运行以下命令，可在独立配置目录中检查自绘标题栏、Windows 拖动区域、双击、按钮、主题与 DSP 滑块，并导出界面截图。首次检查请使用新的报告目录。

```powershell
dotnet run --project SoundConvertClient/WindowChecks -c Release -- artifacts/appearance --appearance
```

实板播放检查的命令格式为 `dotnet run --project SoundConvertClient/WindowChecks -c Release -- <报告目录> --wired-playback <本机 IPv4> <开发板 IPv4> <设备 ID>`。仅在目标板空闲、USB 接本机、支持 48 kHz / 24 位且本机连接独立耳机时使用。检查使用隔离配置启动真实后台，向已核实序列号的 USB 声卡发送测试音，本地监听静音并限制增益为零。它会保存播放统计和界面截图，不刷写固件。

无线控制回归可追加参数 `--wireless-control`。它在同一回环网卡依次连接有线、无线、有线三个 TCP 会话，验证正式设备页按能力切换、开发板 Wi-Fi 搜索、电脑 SSID 自动匹配、首次输入密码和跟随开关。

在 Windows 桌面会话中，从仓库根目录运行：

```powershell
dotnet run --project SoundConvertClient/WindowChecks -c Release -- artifacts/tray-window-checks
```

检查真实 Avalonia/Win32 窗口和系统托盘回调，覆盖启动收起、连续最小化与恢复、两个设置同时开启、最大化恢复、关闭收起、托盘菜单打开、第二实例唤醒、普通最小化、未配置设备时启动收起及 `--tray` 启动。

测试通过反射启用主窗口的正式托盘处理逻辑，并抑制后台初始化。配置仅写入报告目录内的 `data`，不访问板卡、播放音频或修改登录启动项。运行前应退出其他桌面客户端，以便验证单实例唤醒。

结果写入 `result.json`，恢复后的主窗口画面写入 `restored-main-window.png`。返回码为 0 表示全部通过；追加 `--hold` 可保留最后的窗口，供实际画面检查。直接启动生成的 `WindowChecks.exe` 也会保留窗口，报告默认写到仓库的 `artifacts/tray-window-checks`。测试会在桌面上显示窗口。
