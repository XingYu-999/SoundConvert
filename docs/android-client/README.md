# Android 客户端完整设计方案

版本：设计稿 1.0 · 2026-10-23 · 源码基线 `c62957a` / `VERSION 0.12.12`。

> **当前实施状态（2026-10-23）：** 本目录主体保留设计阶段快照。Android 已进入可构建、可安装的开发预览，验收机改为用户指定的 Xiaomi Mi 10（Android 13/API 33）。实际实现、测试结果和缺项请看 [实施与 Mi 10 验收](实施与Mi10验收.md)，构建与使用见 [Android 工程说明](../../SoundConvertClientAndroid/README.md)。下文“仅模板/未安装”等表述属于原设计基线，不作为当前实施结论。

**目标：在现有 `SoundConvertClientAndroid` Kotlin / Jetpack Compose 工程上，实现与当前 Avalonia 客户端对应的网络音频、设备控制、配置和维护功能，并按手机交互重新设计 UI。** 本次交付是方案、UI 设计稿与测试设计，未实现客户端业务、未安装 APK、未烧写开发板。

## 阅读导航

| 文件 | 内容 |
| --- | --- |
| [当前实施与 Mi 10 验收](实施与Mi10验收.md) | 开发预览范围、指定手机、真实检查结果、未实现功能与复现脚本 |
| [UI 设计细则](01-UI设计.md) | 导航、页面、尺寸、颜色、组件、状态、操作反馈、无障碍 |
| [架构与协议实现](02-架构与协议.md) | 模块、状态机、线程、网络、双向音频、事务、Android 生命周期 |
| [AI 完整测试方案](03-AI测试与验收.md) | 确定性测试、协议替身、ADB 真机、视觉检查、音频仪器验证、发布门禁 |
| [实施任务与交付](04-实施任务.md) | 分阶段任务、依赖、完成条件、回退、AI 执行任务模板 |
| [UI 设计图册](ui-design.html) | 可在浏览器打开的移动端页面图稿；示例数据，不连接真实设备 |
| [日常使用图](ui-preview-daily.png) / [设备配置图](ui-preview-device.png) / [诊断维护图](ui-preview-system.png) | 图册完整页面截图，便于直接预览 |
| [本轮设计校验记录](设计校验记录.md) | 文档链接、需求覆盖、浏览器排版检查与未验证边界 |
| [现行协议参考](../02-通信协议.md) | 配合当前 C# / C 固件源码使用，历史设计不作为现行接口 |

## 1. 已核实的工程和设备

| 项目 | 当前事实 | 对方案的影响 |
| --- | --- | --- |
| Windows 解决方案 | `SoundConvertClient/UsbAudioBridge.slnx`：Core、Runtime、Engine、App、Checks | 复用契约、算法和测试思想，按平台重写，不搬运 Windows 进程实现 |
| Android 入口 | `app/src/main/java/com/example/soundconvertclient/MainActivity.kt`，仅 Hello Android | 需要从模板建立实际业务层 |
| UI 技术 | Kotlin + Compose + Material 3 | 沿用现有工程；不改成 Avalonia Android |
| SDK | minSdk 24；compileSdk / targetSdk 37 | API 24–37 分层处理；当前手机不能代表 API 37 验收 |
| 构建配置 | AGP 9.4.1、Gradle 9.6.0、Kotlin Compose 插件 2.2.10、Compose BOM 2026.02.01 | 是源码声明值，本轮未跑 Gradle，不代表组合已构建通过 |
| Java 配置 | 源/目标兼容 11；daemon toolchainVersion=25 | 区分字节码目标和 Gradle JVM；A0 核验实际 JVM/插件兼容性 |
| Android Manifest | 尚无网络、麦克风权限和前台服务声明 | 业务启动顺序必须纳入权限门控 |
| 手机 | ADB 实读 Xiaomi 23127PN0CC，Android 16 / API 36 | 主验收机；通过无线 ADB 识别成功 |
| 显示 | ADB 实读 1200 × 2670 px、480 dpi | 约 400 × 890 dp，扣除状态栏/手势区后布局；不能把 px 当 dp |
| 网络实现 | 当前文档和 Core 使用 UDP 广播、UDP 音频、TCP 控制；csproj 未检出 Npcap / SharpPcap / PacketDotNet 依赖 | 不增加原始以太网、Npcap、VPN 抓包依赖 |
| UI 依据 | App.axaml、Views/*.axaml，以及 `docs/images/readme/` 的主页、播放、虚拟声卡截图 | 继承当前视觉和信息语义，截图是仓库参考图，不是本轮桌面运行实测 |

ADB 查询只读取设备清单、系统版本和显示尺寸；没有录音、改网络、改权限、安装或卸载软件。无线 ADB 的 mDNS 标识会变化，测试脚本每次重新选择目标，不能固定 transport_id=1。

## 2. 产品范围与技术结论

### 2.1 可以实现，而且值得实现

现有网络协议不依赖 Windows，移动端可直接与固件互通。手机可承担随身设备管理、Host 音频监听、麦克风回传与诊断，无需 PC 常驻。Wi-Fi 抖动、Android 音频路由和前台服务是新增工程工作，不是删除功能的理由，也不能由“无线 ADB 已连接”推导出音频链路已通。

推荐技术路线：**Kotlin + Compose + 单进程前台服务 + AudioTrack/AudioRecord 首版后端 + 可替换 Oboe 音频后端**。协议和 DSP 使用独立可测试模块。Android 与 Windows 使用同一份字节级测试向量，不要求共享二进制库。

| 路线 | 收益 | 代价 | 结论 |
| --- | --- | --- | --- |
| Kotlin / Compose 原生 | 沿用新工程，权限、服务、路由、UI 测试接入直接 | C# 协议和 DSP 需要移植 | 推荐 |
| Avalonia Android | 部分 VM / C# 算法可能共用 | 仍需重写平台音频和后台层，当前原生工程需替换 | 不作为本方案主线 |
| WebView / PWA | UI 原型快 | 浏览器不直接提供本项目原始 UDP/TCP 与后台音频能力 | 不适合正式客户端 |
| 从首版全面 NDK 化 | 可减少音频热路径 GC，接近系统原生路径 | JNI、跨语言测试和崩溃分析成本提前增加 | 通过接口预留，性能证据触发替换 |

AudioTrack 能否达到目标须实测；官方低延迟建议优先考虑 Oboe。首版选 AudioTrack 是为缩短协议与业务验证路径，**不作比 Oboe 更低延迟的承诺**。当 AudioTrack 无法满足本方案门禁时，在相同输入、缓冲和设备路由下 A/B Oboe，再决定默认后端。[Android 音频低延迟说明](https://source.android.com/docs/core/audio/latency/app)

### 2.2 “功能一致”的验收定义

1. 网络和板端业务达到对应功能闭环，而不只是页面上有按钮。
2. 播放、麦克风、USB 模拟、管理连接分别显示、分别控制；允许双向同时工作。
3. Windows 特有机制以 Android 等价行为替代：托盘→前台通知；WASAPI→Android 音频后端；命名管道/Job Object→服务生命周期与资源监管。
4. 手机不读取 Host 歌曲/封面，不加入元数据服务或 Host 绝对音量同步；HID 按键仍通过板端转发。
5. 全量完成前发布的里程碑版必须标注缺项。不得把暂缺固件烧写、DSP 或广播恢复的版本称为“完整复现”。

## 3. 完整功能对照与可追踪需求

优先级 P0=基础链路与可靠性，P1=完整功能，P2=实验能力。P2 不代表可以从最终范围中消失；需要能力门控、实验标识或明确未验收。

| ID | 桌面功能/源码入口 | Android 对应设计 | 优先级/验收 |
| --- | --- | --- | --- |
| F01 | DevicesPage 搜索网卡 | 选择 Wi-Fi / Ethernet Network，显示 IPv4；不要求互联网验证 | P0，多网络不串线 |
| F02 | UABD 搜索/取消 | 广播发现、按 device_id 合并、显示过期与无 IP 设备 | P0，真实 AP + 替身 |
| F03 | ManualConnectDialog | IPv4、TCP 端口、选定网络，连接后核实身份 | P0，错误 IP/端口 |
| F04 | HELLO/owner | 管理/只读状态、BUSY_OWNER 与两个 TCP 槽 | P0，Windows 共存 |
| F05 | 自动连接/重连 | 显式启动 App 后按最近成功 ID 和原网络尝试；手动断开取消 | P0，不接管旧 IP 的其他设备 |
| F06 | OverviewPage | 工作台展示 USB/播放/输入状态与快捷入口 | P0，状态分离 |
| F07 | OutputDeviceSelector | 系统默认/扬声器/有线/USB/蓝牙路由，显示实际路由 | P0，首验内置/有线；其余扩展实测 |
| F08 | AudioReceiver | PCM 接收、端口协商、PROBE、保活、格式切换 | P0，10 种播放格式 |
| F09 | 输出音量 | 手机媒体音量显示/系统音量面板，和本应用增益分开 | P0，音量键变化同步 |
| F10 | AudioPage 稳定性 | 20/40/80 ms 档与 4–100 ms 自定义缓冲上限 | P0，上限与实际延迟分开 |
| F11 | AudioLevelPanel | 左右声道峰值/RMS、削顶、数据新鲜度 | P1，标准信号对照 |
| F12 | ImaAdpcm | PCM/IMA ADPCM 选择，显示有损及 24→16 量化 | P1，能力门控 |
| F13 | AudioFec | XOR4 FEC，修复与永久丢失分别统计 | P1，1/4 丢包恢复与多包失败 |
| F14 | 重采样/DriftController | 有界缓冲、时钟漂移补偿、质量档 | P0/P1，长时无单向积累 |
| F15 | AudioProcessingPanel | 单声道、平衡、三段 EQ、限幅、输出上限、恢复渐变 | P1，对照 C# 向量 |
| F16 | 本地增益/静音 | 只作用于本 App 输出，不停止流 | P0，其他 App 音量不联动 |
| F17 | HostQuickControls | 上一曲、播放/暂停、下一曲、音量减/加、静音 | P1，逐键下发；不臆测播放器状态 |
| F18 | SET_INTERNAL_VOLUME | 板端内部音量 0–100 和静音 | P1，最新值合并、最终读回 |
| F19 | InputDeviceSelector/InputPage | 麦克风选择、显式开启、独立停止、3 秒电平检测 | P0，权限与物理采集 |
| F20 | MicrophoneSender | UABM 单声道回传、分数帧、播放优先策略 | P0/P1，9 种协议格式 |
| F21 | 输入增益与板端增益 | App 发送增益/静音；板端 −60..0 dB/静音分开 | P1，Host 改写读回 |
| F22 | USB 模拟启停 | revision 防陈旧，START/STOP 结果读回 | P0，不与播放按钮混同 |
| F23 | UsbProfileSelector | 音箱/通用音箱/耳机/耳麦，Windows 兼容选项 | P1，耳机 profile 禁止录音 |
| F24 | USB 名称/格式集合 | 草稿/已保存/当前枚举三份状态；播放与录音格式分开 | P1，完整配置事务 |
| F25 | LD2 与 IDENTIFY | 指示灯模式保存、闪灯识别 5 秒 | P1，真实灯光验收 |
| F26 | NetworkPage | DHCP/静态 IP/前缀/网关/DNS，试用、确认、回滚 | P0，断线恢复且不误提交 |
| F27 | UDP 广播恢复 | 无有效 IP 时 UABD 网络维护 | P0，AP 广播交付作为硬件门禁 |
| F28 | 状态监视与日志 | 采样间隔、快照、筛选、搜索、导出、清理本地日志 | P1，过期数据显示明确 |
| F29 | 四项 UDP 端口 | 板/手机 × 播放/输入，自动或手动、显示实际协商值 | P1，冲突/旧固件 |
| F30 | 时间与频差观测 | Legacy、ObserveOnly、ClockAssistExperimental | P2，三时钟资格判断与自动回退 |
| F31 | FirmwareFlashWindow | 选择/校验 UF2、OTG BOOTSEL 烧写、重启重新发现 | P1，独立真机门禁，见架构文档 |
| F32 | 设置/退出 | 后台运行通知、重连、连接语音提示、停止并退出 | P0/P1，进程重建无隐式采集 |
| F33 | 关于/更新日志 | APK/协议/固件版本、许可证、兼容情况、更新日志 | P1，不伪造在线升级 |

## 4. 手机工作流

### 首次使用

打开 App → 选择局域网网络 → 按系统版本申请局域网权限 → 搜索板卡/手动连接 → HELLO 与能力读取 → 显示管理或只读 → 管理连接按桌面行为尝试开始监听 → 请求音频焦点并显示通知 → 有效 PCM 到达后显示“监听中”。USB 模拟已停止时只显示等待，不能偷偷启动模拟。

麦克风始终单独点击“启用麦克风”后请求权限并建立 CAPTURE 会话。连接成功、打开页面、重连和系统重建都不构成首次采集授权。

### 常用操作

工作台保留两条清晰链路：`USB Host → 开发板 → 手机播放`、`手机麦克风 → 开发板 → USB Host`。点击卡片进入独立播放/输入页面。Host 六键控制与内部音量同组，手机媒体音量留在播放卡片，避免同名“音量”误操作。

### 改配置

编辑草稿 → 查看差异与音频中断提示 → 保存 → 停止相关流和 USB 模拟并确认 → VALIDATE/PREPARE/APPLY → 确认读回/新地址可达 → CONFIRM → 按原意图恢复 USB 和播放。进程被杀后恢复事务信息，首先查询，不再次执行 APPLY。

网络改址用 device_id 重新发现，不能只尝试旧 IP。手机不能到达候选网段时应回滚；不偷偷修改手机 Wi-Fi 静态地址来“救”事务。

## 5. 平台行为与权限基线

| 项目 | 设计规则 |
| --- | --- |
| 基础网络 | `INTERNET`、`ACCESS_NETWORK_STATE`；仅实际使用 Wi-Fi 管理 API 时增加对应权限 |
| API 37 局域网 | 在 Android 17 且 target≥37 时声明/申请 `ACCESS_LOCAL_NETWORK`，拒绝时禁用发现/连接并给恢复入口 |
| Android 16 | 局域网保护为 opt-in 测试；不能照搬 API 37 申请逻辑，专项场景按官方兼容开关与 `NEARBY_WIFI_DEVICES` 测试 |
| 麦克风 | `RECORD_AUDIO`，在可见界面发起；拒绝仍可监听和管理 |
| 前台服务 | `FOREGROUND_SERVICE`；按实际业务使用 mediaPlayback / microphone 及对应 API 34 权限；仅后台管理连接使用 connectedDevice 时满足该类型实际前置条件 |
| 通知 | API 33+ 请求 `POST_NOTIFICATIONS`，拒绝时解释后台可见性并保留 App 内停止入口，不把通知许可当作录音许可 |
| Wi-Fi 锁 | 按实测需要短期持有 MulticastLock/WifiLock，严格配对释放；不能假定锁可以解决 AP 广播隔离 |
| 蓝牙 | 路由枚举/控制涉及的蓝牙 API 按版本处理权限；拒绝时使用系统默认，不阻断基本网络功能 |
| 固件 | `android.hardware.usb.host` feature（建议 required=false），使用 USB 设备级授权；选 UF2 用系统文件选择器 |
| 日志 | App 私有目录；分享使用 FileProvider/系统分享或 SAF，不索取全盘管理权限 |

Android 17 的局域网限制覆盖 TCP 和 UDP（含广播）收发；当前自定义 UABD 不可直接替换成 NSD picker 后宣称免权限兼容。[Android 局域网权限](https://developer.android.com/privacy-and-security/local-network-permission)

前台服务类型、麦克风的 while-in-use 限制以及必要权限必须按 OS 分支实现。服务不是永不被杀保证。[前台服务类型](https://developer.android.com/develop/background-work/services/fgs/service-types)

## 6. 质量目标与完成定义

以下为首轮工程目标，不是现有性能结果。A0/A3 完成基线测量后冻结阈值；调整需记录理由，不能测试失败后静默放宽。

| 指标 | 目标及工况 |
| --- | --- |
| 协议 | 标准向量逐字节一致；非法长度/身份包拒绝率 100%；无崩溃/无限分配 |
| 可交互性 | 小米 400 dp 常用控制立即反馈；状态更新 P95≤100 ms（本地 UI），不含网络完成时间 |
| 连接 | 指定测试 LAN 中成功连接 P95≤3 s；超时可取消，5 s 握手失败有明确提示 |
| 发现 | 指定不隔离 AP 的 30 次发现全部找到目标，单轮≤3 s；无 IP 恢复另列 |
| 音频连续性 | 48k/16 双声道 + 单声道回传，受控良好 Wi-Fi，30 min 无永久缺口/客户端欠载/崩溃；压力环境单独统计 |
| 缓冲 | 40 ms 档下软件队列受上限约束；系统输出排队量另报；不把 40 ms 当物理延迟 |
| 延迟 | 内置/有线首轮目标：监听物理端到端 P95≤150 ms，回传≤150 ms，双向回环≤300 ms；蓝牙单独基线 |
| 长时 | 小米锁屏双向 2 h 门禁；发布前 8 h，记录温升、耗电、热降频、Wi-Fi 抖动和资源趋势 |
| 退出 | 停止并退出后本地采集/输出、socket、锁、前台服务在 2 s 内释放；板端远端会话按实际 STOP/租约终结单独记录 |
| 泄漏 | 100 次连接/断开、100 次播放/输入启停后无遗留任务/采集句柄/端口；内存回到合理稳定区间 |
| 功能完成 | F01–F33 都有结果、证据和限制；关键真机项未测时版本只标为开发预览 |

## 7. 本轮交付与后续边界

本轮只增加 `docs/android-client/` 方案产物和原安卓说明的导航链接。不修改 Android/C#/固件业务源码，不提交或推送 Git。设计图中 IP、统计与状态均为示例，不是手机测量值。

下一轮按 [实施任务](04-实施任务.md) 的 A0 开始：先证实可构建安装和最小权限路径，再做协议/音频；不要一次提交所有页面与全套音频实现后才验证。
