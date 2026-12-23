# SoundConvertBoard 固件

V0.14.4 为有线 PCM 和 IMA 增加可协商的限时补发。启用后，Core 1 保存最近 32 个已提交的音频包，只接受协商端点和当前流的请求。每次最多补 12 包，最多处理 6 ms，让实时音频先发。切换 USB 代际、停止流时清除历史索引。与 XOR 纠错互斥，SBC 维持原调度。

V0.14.3 在 1 ms 模式下由 Core 0 发布的 USB 块直接驱动发送，减少第二个定时器带来的相位等待。2–12 ms 继续按时隙记录边界，运行中切换时先放行旧时隙已采集的块。保持原有 SENDOK、流代际、发送截止时间和 USB 反馈目标。常用整数统计和普通 JSON 键使用有界序列化，固定增益路径跳过逐帧除法。已安装 V0.14.2 的有线板可使用签名包直接升级。

有线板 V0.14.1 支持 PCM、IMA ADPCM、SBC 的 1–12 ms 定时发送和运行中调整间隔。Core 1 在时隙到达时记录已采集 USB 块的边界，再按 W5500 的 SENDOK 逐包发送。关闭定时发送或连接未请求此功能的客户端时沿用原调度。桌面端按有线板能力开放定时控制，有线和无线使用各自的配套固件版本。

## 有线板局域网升级

V0.14.2 起，W5500-EVB-Pico2 支持通过以太网接收签名升级包。首次使用或从单分区固件迁移时，先在 BOOTSEL 下写入 `SoundConvertBoard-partitions.uf2`，再重新进入 BOOTSEL 写入 `SoundConvertBoard.uf2`。配套文件和应用清单在客户端 `Firmware/0.14.4/` 下。请勿混用无线板分区表。

首次迁移时，分区表会覆盖单分区旧固件的启动区。若只完成了这一步，板卡会停在 RP2350 启动盘，USB 声卡和以太网服务都不会启动。此时直接写入 `SoundConvertBoard.uf2`，无需重写分区表。客户端会提前校验配套应用，第一步完成后自动切换到应用，需再次选择启动盘并确认写入。启动后可用 `OTA_INFO` 检查 `layout_status=OK` 和 `trial_pending=false`。

连接后点设备卡片的「固件升级」。板端在现有管理会话上处理 `OTA_INFO`、`OTA_BEGIN`、`OTA_WRITE`、`OTA_FINISH` 和显式签名回退 `OTA_RESTORE`。使用有线板专属包头 `SCF1W550`，校验 P-256 签名和 SHA-256，按 2048 字节分块写入备用分区，最后提交首扇区。ROM 试启动后，USB 和 W5500 初始化成功才确认新固件，桌面端另行检查联网情况、设备身份、版本和分区。

首次构建会生成本地签名私钥 `.ota/wired.key`，请单独备份，后续构建须复用同一密钥。可通过 CMake 的 `UAB_OTA_SIGNING_KEY` 指定已有 P-256 PKCS#8 DER 密钥。更换公钥需要通过 USB 安装新应用，私钥不进入固件、客户端或版本库。

V0.12.2 新增 LD2 指示灯配置，默认 USB 已枚举空闲呼吸、双向音频传输时闪烁，另有常灭、常亮、持续呼吸及持续闪烁。Flash 配置 v8 兼容读取 v1–v7，旧记录默认自动。Core 0 独占 GPIO25 硬件 PWM，Core 1 通过原子请求设置模式及临时识别。配置保存沿用停止模拟后的确认事务。固件已编译及宿主检查，尚未烧写本版本或进行灯效实板验收，见[验收记录](../docs/46-LD2指示灯配置与验收.md)。下文旧版记录按标注版本理解。

当前功能已精简：删除歌曲名称、歌手、封面、时长／进度、Windows／Android媒体会话读取、配套发送应用及配对服务；删除Windows Host绝对音量设置和网络改写播放Feature Unit的旧接口。保留UAC1音频、音量±／静音／播放暂停／上下曲HID键、独立声卡内部音量和电脑耳机输出控制。内部音量上电80%，0–100%线性幅值，运行时配置，重启恢复默认；USB软断连保留。升级前退出旧前台及后台，使用完整新目录。当前依据见[协议功能精简验收](../docs/24-协议功能精简与内部音量验收.md)。以下旧版记录按其标注版本理解，已删除的歌曲／Host绝对音量功能不再适用于当前版本。

V0.9.4 历史记录。该版本读取根目录 VERSION；当前有线构建读取 WIRED_FIRMWARE_VERSION。网络名称使用 `W5500-EVB-Pico2`，DHCP 携带主机名，空闲 Socket 7 提供局域网 NetBIOS 查询应答。已完成编译及宿主回归，未烧写或进行本版本实板验收。见[文档23](../docs/23-网络名称与接收地址显示验收.md)。

V0.8.0 历史批次：四预设采用同一描述符 staging 校验路径，新增独立麦克风 FU7 与配置记录 v7/795字节；保持 UAC1。状态通知端点仅实验构建启用，正式默认关闭。 本轮Windows指定耳机与双向实板范围已验证；手机实机等待后续Wi-Fi ADB，整机挂起与长期测试保持未测。见[实施验收](../docs/18-USB扩展全任务实施与验收.md)与[使用说明](../docs/19-播放端元数据与音频扩展使用说明.md)。

以下旧版段落保留为历史说明（不作为当前功能入口）。

V0.3.0 历史固件，根目录 VERSION 为版本来源。UAC1增加独立单声道IN端点0x82、UDP49163和麦克风FIFO/流控；默认录音48k/16，播放保存默认四种48/96k×16/24-bit。控制JSON期间优先穿插播放服务，详细范围见[文档15](../docs/15-双向音频与麦克风实施验收.md)。新增可协商 IMA ADPCM 实时编码，PCM 默认兼容；每包独立状态，支持压缩后的 XOR-4 修复。USB FIFO 容量与 6 ms 反馈目标保留；不因压缩而取消异步接收缓冲。最新实板与精度边界见 [文档 14](../docs/14-起播水位修复与传输压缩验收.md)。本轮改善 USB FIFO 余量、增加只读反馈与队列诊断、提供稳定增益快路，SPI 实际为 25 MHz，音频发送按 SENDOK 维护完成状态；可协商 XOR-4 修复包，默认关闭。已完成 DAP-link 写入/校验，配置区保留。前后指标及实板边界见 [文档 12](../docs/12-音频升级前后指标与实板验收.md)。固定 TinyUSB 提交需带 vendor 中的只读诊断补丁，Build-All 会校验并按需应用，不重置上游工作区。后文 0.x.0-dev 为历史记录。

本工程面向 W5500-EVB-Pico2（RP2350、实测 W25Q16JV 2 MiB Flash）。
Core 0 拥有 TinyUSB，Core 1 独占 W5500；USB 回调不调用网络驱动。

## 构建与烧写

使用 Pico SDK 2.3.1、Arm GNU 15.2.Rel1、CMake 与 Ninja。SDK 自带的旧
TinyUSB 没有本项目使用的 UAC1 API，须使用 `vendor/DEPENDENCIES.md` 中
锁定的 TinyUSB 提交。当前计算机已有 `D:/GithubClone/tinyusb`。

1. 0.4.0-dev 起不需要配对码、配对文件或本地密钥头文件，直接配置和构建：

   ```powershell
   cmake -S SoundConvertBoard -B SoundConvertBoard/build -G Ninja -DPICO_TINYUSB_PATH=D:/GithubClone/tinyusb
   cmake --build SoundConvertBoard/build -j 8
   ```

2. 构建目录生成分区表、应用 UF2 和 `SoundConvertBoard.scfw`。通过上述 BOOTSEL 流程安装，不要把应用 ELF 直接写到物理 Flash 起点覆盖分区表。

两个应用分区各 1012 KiB，物理偏移分别为 `0x2000` 和 `0xFF000`，结束于 `0x1FC000`（不含）。ROM 将活动分区映射到 XIP 起点，配置读取使用未重映射的物理地址。最后两个独立 4 KiB 槽保存配置，记录
包含 CRC、版本和独立提交页；写失败保留另一个旧槽。普通固件更新只写镜像
覆盖范围，整片擦除会删除配置。设备 ID 由板载唯一标识派生，不依赖本地配对材料，也不保存在用户配置槽内。

## 当前实现

0.5.0-dev 提供 UAC1 双声道 16/24-bit 的 10 种格式、运行时格式子集和网络 USB Feature Unit 主音量控制；协议与 Flash v3 迁移详见 [当前改版说明](../docs/10-主页与虚拟声卡配置.md)。以下旧双档与描述符尺寸为历史说明，以该文档及实际能力应答为准。

- W5500 硬件 TCP/UDP；默认 DHCP，无租约时不回退到随机/历史静态地址。
- DHCP 初次获取、同址续租、T1/T2、NAK、租约到期；DHCP 与静态候选均先
  执行 ARP Probe，再开放 IP 业务；检测到冲突撤销地址。
- UABD UDP 双向广播发现和配置（含无地址或同广播域不同 IP 子网）；免配对网络事务、短期
  challenge、重试缓存、确认窗口和回滚。无 IP 时仍保留UDP 广播恢复。
- UABC 两个 TCP 槽；HELLO 直接建立会话、序号与 boot 校验、有限拼帧、
  JSON 重复键/UTF-8/嵌入 NUL 拒绝。副作用请求缓存 32 条，每条 60 秒。
- 上电自运行：Core 0 先加载已提交 USB 名称，再立即开始模拟，随后才启动网络。
  不等待网线、DHCP 或认证；本次运行中手动停止后的重连不自动开始，整机重启
  会再次自动开始。USB 名称与网络配置分开事务，均要求停止模拟后写入。
- USB 名称与 `formats_mask` 事务持久化；支持 16-bit 44.1/48/88.2/96/176.4/192 kHz，
  packed 24-bit 44.1/48/88.2/96 kHz，均为双声道。Flash v3 迁移 v1/v2 时保留名称、网络和 revision。
- 上位机可用 USB_SET_FORMATS 收窄已保存格式的运行时子集，不写 Flash；停止后更新描述符再重新枚举。
- UAC1 Feature Unit 仅主音量/静音：channel 0，−60～0 dB、完整 Q8.8（1/256 dB）步长；L/R
  控制位图为零并拒绝请求。主增益对双声道 PCM 各应用一次，避免 Windows
  同时设置 master/L/R 时重复衰减。完整十格式模板 590 B，实际配置按选中子集生成，`bcdDevice=0x0200`。
- PROBE、各采样率 floor/ceil 一毫秒帧数的动态音频包、来源绑定、keepalive 和旧 generation 失效；事件与统计
  订阅、有限 IDENTIFY、应答后 REBOOT、双核看门狗。

网络配置通过 TCP 修改前需先停止 USB。UDP 广播恢复的 NET_APPLY 会暂停 USB，
以便确认时安全写 Flash；确认后仍保持停止，用户显式开始模拟。

## 明确限制

业务端口当前固定为 49160/49161/49162/49163（发现/控制/播放/麦克风）；UAC2、32-bit PCM、24-bit / 176.4/192 kHz、
改业务端口、恢复出厂不提供实现，能力
和命令返回须按实际处理。USB 主机侧 UAC1 mute/volume 由 USB owner 处理，GET_INFO/GET_STATS 回报真实主音量、静音与 revision。同机 Windows 通过匹配 USB serial 的 Host endpoint 写音量；外部 NS/手机可设置板端 Feature Unit，Host 后续写入可覆盖，远端系统 UI 不会被强制同步。

网络使用同步短 SPI burst；没有宣称 DMA、最坏调度期限或全网络压力通过。
WIZnet 底层命令寄存器仍有短轮询，芯片不响应时由双核看门狗恢复。
`audio_packets_sent` 是提交数，`audio_send_completions` 才是硬件 SENDOK；
两者都不代表 PC 播放确认。`RESET_STATS` 只清网络运行计数，USB 计数按
本次 boot 累计，并由返回字段明确说明。

编译、模拟回归和真实硬件测试必须分别记录。测试程序及边界说明见
`tests/README.md`；实机证据由仓库 `artifacts/acceptance` 中的报告提供。

启动策略在 v8 改为上电自运行。v7 首次认证后启动的实机记录保留为历史证据；
新策略须单独验证无管理连接、持久化名称和手动停止后的重连行为。

0.3.0-dev 使用真实 Host alternate/rate 驱动 PCM 与网络格式；高规格 1 ms 为96帧/576B PCM、624B UDP。增益与静音用1ms渐变，源代次重新开始淡入；USB短块结束旧代次，不伪造连续时间轴。此修改不能替代真实Host高规格和爆音长测。
