# RP2350B-Plus-W 无线音频桥

面向微雪 RP2350B-Plus-W / RM2（CYW43439），使用原生 USB UAC1 + HID 和 2.4 GHz Wi-Fi STA。独立目标为 `SoundConvertBoardWireless`，不链接 W5500 或自有 DHCP。提供 Wi-Fi 音频和 Bluetooth Classic 控制。已在 Flash 标识为 `20 40 18` 的实板上验证固件烧写回读、USB 配网握手和 Wi-Fi 扫描。接入网络、配网保存和长时音频仍待实机验收。

## 当前能力

- 48 kHz / 16-bit：USB主机双声道播放传到网络客户端，客户端单声道麦克风传回USB主机。
- UABD 发现、UABC 控制和 UABA 音频。播放可选 PCM、IMA ADPCM 或 SBC，支持 XOR4 纠错。SBC 通过 Wi-Fi/UDP 传给 PC，在 PC 的播放设置中选择和调整 bitpool。
- Core 0独占TinyUSB；Core 1独占CYW43/lwIP RAW和配置事务，采用poll模式。
- WPA2-Personal/AES、显式开放网络、隐藏/原始字节SSID、可选BSSID、DHCP和RFC5227地址冲突检测。
- CDC独立维护模式，扫描/试连/确认/回滚，v10双槽（兼容 v1–v9）和可恢复凭据清除；Windows配网窗口及CLI。

无线板支持桌面端通过 Wi-Fi 安装签名固件。静态 IPv4、WPA3/企业认证、SoftAP、BLE、复合 UAC/CDC 和高规格未开放。无线无 W5500 时钟观测或 SENDOK，tx_submitted 只表示 lwIP 接受了数据。

V0.13.2 在 USB 播放 FIFO 达到反馈目标水位后起播。两个核心之间最多暂存 64 个 1 ms 音频块，以便在 Wi-Fi 短暂停顿后继续发送。配套 Windows 客户端在实际使用的 WLAN 接口上请求媒体流模式，并在结束监听时释放。

播放器可在 `STREAM_PREPARE` 中请求 `audio_bundle_v1: true`。无线板在关闭 XOR4 时确认该选项，将最多四个完整 UABA 音频包放入一个最长 1200 字节的 UDP 数据报。包头是 `UABM`、一字节版本 1 和一字节包数，后接原有 UABA 包，可按各自包头的负载长度拆分。尾包等待上限为 8 ms。旧客户端和 XOR4 模式继续使用单包格式。

V0.13.3 另支持 `audio_repair_v1`。双方协商成功后，板端在本次监听期间保留最近 24 个已发送的数据报。接收端发现序号缺口后，可从原播放 UDP 端口发送 28 字节的 UABR 请求，包含版本、请求包数、保留位、流 ID、世代、首缺序号和令牌。板端每次最多补发四个数据报。接收端按序解码，超出补发窗口后继续播放。Windows 的「无线稳定 480 ms」档位为补发留出播放时间。

V0.13.4 使用 64 KiB 的可变长度 USB 音频队列。在 48 kHz、16 位双声道下可容纳约 290 ms 的采集数据。桌面端可从状态中的 `wifi_join_rssi_dbm` 查看板卡取得地址时的 Wi-Fi 信号强度。

V0.13.6 在播放页的「高级稳定性设置」中增加「PCM 定时发送（2 ms）」。启用后，固件按 2 ms 时钟发送此时已采集的 PCM 数据，空时隙不发包，繁忙后跳过错过的时隙。每个数据报最多携带四个原有 USB 音频块，并受 1200 字节上限约束。PC 和无线板通过 `timed_pcm_2ms` 明确协商，继续沿用 UDP 探测、采样序号和可用的按需补发。关闭该选项后恢复原来的编码和纠错设置。 补发缓存预留 12 KiB，按实际数据报长度写入，最多保留最近 24 个数据报。

2026-11-26 使用同一无线板和 Realtek 耳机进行两轮 80 ms 缓冲对照，每轮 60 秒。原有 SBC（bitpool 32）的 USB 输出端点至耳机回环延迟中位数两次均为 132 ms，定时 PCM 为 112、120 ms，四轮均无播放缺帧或稳态欠载。定时 PCM 的主 UDP 负载约 1.944 Mbit/s，原有 SBC 约 0.379 Mbit/s。40 ms 档两种方式均出现欠载。

## 自动播放调节

桌面 V0.14.2 使用原签名的 V0.14.0 板端固件。无线 PCM 自动缓冲初始上限为 400 ms，IMA 和 SBC 为 240 ms；七天内同一设备、接口地址、编码和纠错设置可复用最近学习值。到包或可播放采样出现长间隔时，下一次采样即可提高缓冲上限。自动调大时不中断播放，自动调小时等已有队列排到安全水位再降低上限；收放余量使用渐变速率修正，最大为 ±0.25%。连续稳定至少两分钟后才尝试回落。独立编码的 PCM 和 IMA 允许后续采样先进入按序号定位的播放缓冲，SBC 继续按帧顺序合成。

「持续缺帧时允许自动降码率」默认开启。无线丢包实际影响播放时，自动模式可临时切到 SBC（bitpool 不高于 32），必要时使用板卡支持的 IMA。用户选择保留在设置中。持续稳定五分钟后试回所选编码；短时间内再次恶化会延长下一次试回的等待时间。关闭开关会恢复所选编码。同一 USB 采样时间线上的切换保留当前耳机输出和已排队样本，并在交接处做短渐变。诊断区的输出后端显示实际使用的编码。

V0.14.0 的播放页提供 4–500 ms 缓冲上限和 1–12 ms 发送间隔滑条。默认启用定时发送及两项自动调整，从 80 ms 缓冲和 4 ms 发送间隔开始。定时发送保留选中的 PCM、IMA ADPCM 或 SBC 编码。时隙到达时处理已排队的 USB 音频，超过 MTU 时分多个数据报；SBC 以完整的可解码帧发送。选中 XOR4 时发送独立音频包和校验包。关闭定时发送会恢复原有调度。手动上限、间隔和开关在监听中生效；编码和 XOR4 仍使用「应用并重新开始输出」。

V0.14.0 的原自动策略按 5 秒窗口读取到包间隔、输出回调需求、欠载、缺帧、溢出及补发。出现压力时优先扩大缓冲，持续中断或补发较多时逐步延长发送间隔。持续稳定后逐步降低延迟，间隔至少稳定 30 秒才向下调整，缓冲至少稳定 60 秒才向下调整。无音源期间暂停学习。改变缓冲上限时会重新预填充，改变发送间隔沿当前流协商。

## 局域网固件升级

桌面 V0.14.3 同时将 USB 固件发布到程序安装目录下的 `Firmware/<版本>/`。USB 烧写页按板型选取版本号最高的应用 UF2 并校验，手动选择可覆盖默认值。无线应用仍为 V0.14.0，首次安装分区表需单独选择。

桌面安装包内置配套版本的无线签名升级包、无线 UF2、有线 UF2 和无线首次安装分区表。当前桌面端以配套版本作为业务功能的最低和最高版本。不同版本可以连接维护；设备页显示版本方向和恢复入口。无线 A/B 板自动选中内置包，可升级或同版本重装。支持 `signed_restore_v1` 的固件可明确选择旧签名包并点击「回退」；普通升级仍拒绝降级。无法使用 LAN 升级的设备可进入 USB BOOTSEL，选择对应板型固件。刷写会中断音频。

初次从单应用布局迁移需要两次 USB 写入。构建产物位于 `build-wireless`，操作入口为 Windows 桌面端的「固件烧写」。

1. 核对实物为 RP2350B-Plus-W，按住 BOOTSEL 接入电脑。在「USB 烧写」选择 `SoundConvertBoardWireless-partitions.uf2` 和目标启动盘，确认后烧写。此步替换旧启动布局，两步之间板卡尚不能运行音频应用。
2. 重新按住 BOOTSEL 接入，在同一页面烧写 `SoundConvertBoardWireless.uf2`。同目录保留 `SoundConvertBoardWireless.uf2.manifest.json`。若板卡还没有 Wi-Fi 配置，可通过原有 USB 配网窗口接入局域网。
3. 板卡通过 Wi-Fi 建立管理连接后，在「虚拟声卡 → 设备连接」点击「固件升级」。地址和设备身份从当前控制会话读取。旁边的「识别灯」可让 LD2 闪烁五秒以辨认板卡。也可从侧栏「固件烧写」进入；独立使用时可输入 IPv4 检查目标。
4. 核对设备 ID、当前版本和分区，选择 `SoundConvertBoardWireless.scfw`，点击「升级并重启板卡」。后台暂停音频，沿当前管理连接上传。写入期间 LD2 每秒闪烁四次，终止后恢复原指示模式。99% 时等待板卡上线，桌面端核对设备、版本及新分区，随后恢复管理连接并尝试恢复升级前正在使用的音频流。若 DHCP 改变地址，可重新搜索板卡核对。传输中断后从头重试。

### 存储、签名与恢复

分区 A 和 B 各为 1 MiB，RM2 固件随应用一起升级。板卡用已安装公钥验证包头的 ECDSA P-256 签名、板型、版本和长度，再擦写备用分区。第一个 4 KiB 启动扇区暂存在 SRAM，其余内容逐块读回。整包 SHA-256 一致后才提交启动扇区并请求 ROM 试启动。USB、双核及无线模块完成初始化后确认新镜像，实际局域网连通性由桌面端另行核对。ROM 的 A/B 与试启动机制见[树莓派官方 OTA 示例](https://github.com/raspberrypi/pico-examples/blob/master/pico_w/wifi/ota_update/README.md)。

升级复用现有开放式 UABC 控制会话（TCP 49161）。局域网内取得控制权的主机可发起升级，允许同版本重装，普通升级拒绝较低版本；V0.14.0 起支持独立的显式签名回退。签名验证固件来源。更新命令 `OTA_INFO` 返回协议、板型、版本、分区和块大小，`OTA_BEGIN` 接收签名包头，`OTA_WRITE` 按偏移传输最多 2048 字节，`OTA_FINISH` 校验并切换分区。断开会话或连续 15 秒没有数据时，板卡释放升级状态并恢复 USB 服务。

首次普通构建会在本地创建 `.ota/wireless.key`。请单独备份该签名私钥，后续构建复用它。也可向 `Build-Wireless.ps1 -OtaSigningKey` 指定已有的 P-256 PKCS#8 DER 私钥。更换信任密钥需要经 USB 安装含新公钥的应用。交付给使用者的是两个 UF2、应用清单和 SCFW，私钥只留在构建端。

2026-11-26 在 RP2350B-Plus-W 实板上完成从无分区表的应用迁移、USB 写入回读及 Wi-Fi 双向分区切换。测试使用同版本 V0.13.0 签名包，并通过设备 ID、启动 ID 和分区核对结果。板端模拟 NOR 与桌面回环另覆盖坏包、中断、最终应答丢失及回退识别。物理断电恢复和长时双向音频仍待实测。

## 板型与接线

| 项目 | 设置 |
| --- | --- |
| MCU | RP2350B，双Cortex-M33，150 MHz，rp2350-arm-s |
| Flash | 16 MiB，支持 `EF 40 18`（W25Q128JV）和 `20 40 18`（与 XM25QH128C 标识一致）。其他标识进入只读维护模式。USB 配网握手 `HELLO` 返回实际的 `flash_jedec_id`。 |
| RM2 | WL_ON=GPIO36，DATA/IRQ=37，CS=38，CLK=39 |
| LED2 / UART | GPIO23；GPIO0 TX / GPIO1 RX，3.3V TTL，115200 8N1 |
| LED1 | 无线模块 RM2 的 WL_GPIO0，高电平点亮。固定显示 Wi-Fi 状态 |
| 维护跳线 | **GPIO2接GND，上电采样；退出配网前移除** |
| PSRAM / VSYS ADC | 不使用 |
| 启动布局 | Flash offset 0x000000 .. 0x001FFF 留给 ROM 分区表 |
| 应用分区 | A 为 0x002000 .. 0x101FFF，B 为 0x102000 .. 0x201FFF（物理偏移）；任一运行分区映射至 0x10000000 |
| 蓝牙配对记录 | Flash offset 0x00FFC000、0x00FFD000 |
| 配置双槽 | Flash offset 0x00FFE000、0x00FFF000，各4 KiB |

使用外接跳线，不读取未经实板验证的QSPI/BOOTSEL按键。ROM BOOTSEL保留恢复。Type-C依次连接PC配网和音频主机，不连接两个主机的VBUS。

无线固件在 RM2 初始化后立即点亮 LED1。未配网、断线等待重试、USB 挂起时慢闪（每秒 1 次）；扫描、连接接入点或等待 DHCP 时快闪（每秒 4 次）；取得 IP 后常亮。桌面端指示灯设置和识别命令只控制 LED2。BOOTSEL 模式和跳过 RM2 初始化的 USB-only 诊断固件无法驱动 LED1。

## 构建与验证

依赖锁定Pico SDK 2.3.1、Arm GNU 15.2.Rel1、TinyUSB 2f675abd及诊断补丁；见[依赖锁](vendor/dependencies-lock.json)。CMake自动检查漂移，SDK/工具链/Python路径可用参数覆盖。仓库根目录运行：

```powershell
./SoundConvertBoardWireless/tools/Build-Wireless.ps1 -HostChecks
./SoundConvertBoardWireless/tools/Build-Wireless.ps1 -UsbOnly
python SoundConvertBoardWireless/tools/run_validation.py --offline
dotnet build SoundConvertClient/UsbAudioBridge.slnx -c Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false
```

普通产物在build-wireless，跳过CYW43初始化的诊断产物在build-usb-only。不要使用旧副本的build/SoundConvertBoard.uf2。运行器生成JSON/JUnit和日志，硬件项目SKIP、release_ready=false。见[实现记录](TODO/06-当前实现与验收边界.md)及[软件验证](TODO/implementation-validation.json)。回环检查需本机TCP/UDP权限，窗口检查需桌面会话，L0归档检查另需pypdf。

## 蓝牙数据透传（实验）

配对同一块板后，用网卡建立管理连接，在“播放”页勾选“蓝牙数据透传（实验）”，应用并重新开始输出。麦克风下次启动时切换。取消勾选并重新启动对应音频流即可恢复 UDP。该选项仅在配套固件报告支持时出现。直接选择蓝牙作为搜索接口会建立独立的管理连接。

蓝牙透传使用应用自己的 RFCOMM 帧。PC 仍通过当前 WASAPI 输出设备播放。播放为 SBC 联合立体声，回传为 16 kHz 单声道 IMA ADPCM 语音。无线板 USB 输入端仍为 48 kHz / 16 位。两种编码均有损，双向运行时会共享蓝牙链路。控制、状态和登录会话依赖局域网，断开网络会停止透传。无线干扰、蓝牙重传和串口排队可能增加延迟或产生断音。

## 蓝牙控制和 Wi-Fi 配网

1. 首次使用在 Windows 蓝牙设置中配对 `SoundConvert-<32位设备ID>`。桌面端在“虚拟声卡”的搜索接口选择蓝牙，搜索并连接开发板。Wi-Fi 尚未配置时也可连接。
2. “开发板 Wi-Fi”显示当前保存的网络、地址及试连状态。自动跟随电脑 Wi-Fi 的开关默认开启，保存于板上。客户端在控制连接期间检查电脑当前 SSID，开发板可自动加入开放网络或复用本机已配过的 WPA2 网络。新加密网络首次输入密码，板上保存当前及最近三个网络。Windows 限制读取当前 SSID 或多块无线网卡的连接有歧义时，可手动选择。
3. 搜索 Wi-Fi 可按开发板看到的信号选择网络，也可手输隐藏 SSID。试连成功且取得 DHCP 地址后提交，验证失败或 60 秒超时恢复原网络。手动切换到电脑当前网络以外的 SSID 会在成功后暂停跟随。通过 TCP 切换 Wi-Fi 会断开控制，可用蓝牙查看结果或在新网络重新搜索。首次配网成功后，空配置启动的 CDC 模式会在未安装维护跳线时重启进入音频模式。
4. 需要音频时断开蓝牙，在同一下拉框选网卡。搜索有线、无线开发板共用 UABD，连接后以 UABC 能力响应选择界面。两条链路的 USB 配置、音量、HID、统计及管理端/观察端规则相同。Wi-Fi 的 TCP 控制端口为 49161，音频默认走协商的 UDP 端口。
5. 48 kHz、16 位、双声道播放为 1.536 Mbit/s，单声道回传为 0.768 Mbit/s。1 ms 分包且双向每包 48 字节协议头时合计 3.072 Mbit/s，尚未包含链路开销或 FEC。蓝牙管理连接只提供控制和状态监视。无线发送调度在新音频块排队时放弃待发 FEC，可在统计中的 `fec_skipped_for_audio` 查看次数。

## USB 首次配网

1. Type-C接PC。空配置自动进入CDC；已有配置时GPIO2接地后上电。
2. 客户端点击“USB配网”，按USB serial选择并连接。音频PID=CAFE:402B，维护PID=CAFE:402C；开发VID/PID尚需正式分配。
3. 扫描或手输SSID，选择实际国家和安全模式，输入密码并测试连接；候选仅在RAM。
4. 获取IP后在60秒内保存；试连120秒超时、USB断开或取消会回滚未提交候选。
5. 保存允许USB短暂断开。工具重连同一serial，校验device_id/revision/last_transaction_id。回包丢失先查询结果。
6. 先移除维护跳线，再退出配网并重启、接到音频主机。AP无需互联网。

AP隔离/VLAN可能阻止广播，可手输IP。无AP时USB独立运行；人工停止音频后，Wi-Fi重连不会自动启动。CLI支持隐藏密码交互和JSON命令：

```powershell
dotnet run --project SoundConvertClient/ProvisioningCli -- list
dotnet run --project SoundConvertClient/ProvisioningCli -- --port COM8
# 进入工具后输入configure；COM8仅为示例。
```

电脑不持久缓存密码、不输出请求payload。可使用配对加密的蓝牙链路配网。现有 TCP 控制协议为明文，在可信局域网内使用；板上 Flash 以明文保存 Wi-Fi 配置。

## 固件传输

Windows 客户端的“固件烧写”窗口支持本板。选择 `build-wireless/SoundConvertBoardWireless.uf2`，将配套的 `SoundConvertBoardWireless.uf2.manifest.json` 保留在同一目录。选择 RP2350 启动盘，核对实物为 RP2350B-Plus-W 并勾选确认，然后点击“开始烧写”。命令行也可使用以下脚本。

```powershell
./SoundConvertBoardWireless/tools/Flash-Wireless.ps1 -Image ./SoundConvertBoardWireless/build-wireless/SoundConvertBoardWireless.uf2 -Drive E:\ -BoardModel RP2350B-Plus-W -ConfirmPhysicalBoard
```

ROM INFO_UF2只能识别RP2350，不能识别PCB/容量，操作前核对实物。工具检查全部UF2地址、family、连续块、板型标记和manifest SHA256。写入后可在 BOOTSEL 模式用 `picotool verify` 对照 UF2 回读校验，重启后通过 USB 配网工具的 `HELLO` 核对板型和 Flash 标识。

## 源码入口

board/linker负责板型和Flash；net负责lwIP RAW、Wi-Fi和扫描；uab_network负责兼容业务；protocol/config负责UABP及事务；uab_config_store负责v9与迁移；usb_runtime/usb_cdc_config负责两种USB模式、SPSC环和Flash停机协调；tests/tools直接验证生产模块。

[原方案](TODO/README.md)保留设计背景。当前行为以本篇和实现记录为准。[依赖及许可证](vendor/DEPENDENCIES.md)应随二进制分发。
