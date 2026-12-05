# Type-C 配网与持久化

> 2026-10-24 实现更新：本文保留原设计/基线语境；软件实现和与草案的差异见[当前实现与验收边界](06-当前实现与验收边界.md)，操作见[工程说明](../README.md)，结果见[软件验证](implementation-validation.json)。实板待到货验收。

## USB 工作模式

| 模式 | USB接口 | 用途 |
| --- | --- | --- |
| NORMAL | 现有 UAC1 + HID | NS/手机/PC 音频，保持现有 profile |
| MAINTENANCE | CDC ACM，暂不枚举音频 | 首次配网、无网恢复、状态查询、网络参数保存 |
| COMPOSITE_EXPERIMENTAL | UAC1 + HID + CDC | 仅后续Windows开发选项，需独立验收 |
| ROM BOOTSEL | RP2350 ROM磁盘 | UF2恢复，不承载配网命令 |

维护模式仍运行 Core 1 Wi-Fi 状态机，以便现场试连；禁止音频流启动。没有凭据时默认进入维护模式；已有有效配置时启动正常音频模式。首次配网需PC，连接NS不自动产生Wi-Fi设置界面。

有有效配置但密码遗失时必须有不依赖网络的入口：推荐固件在上电早期、Core 1启动之前，通过经验证的RAM例程短暂读取BOOTSEL键状态，按住超过2秒进入维护模式。启动操作是先正常上电后按键，避免ROM在复位瞬间捕获BOOT导致进入BOOTSEL磁盘。QSPI_SS读取必须使用RP2350适用、禁中断并在SRAM执行的实现；不在音频/双核运行时随意拉QSPI。若该板实测按键时序不可靠，P0改用外接GPIO2到GND的维护跳线并将它作为明确硬件要求，不能发布没有可用物理恢复入口的固件。不要把RESET按钮当普通输入。

可从已有TCP控制会话发 `ENTER_USB_MAINTENANCE`：用户确认停流后，先回响应，停止USB音频，设置一次性重启标记，再watchdog重启进入维护模式。该标记仅短期有效，不当持久配置，掉电清除。CDC `EXIT_MAINTENANCE` 回包后排空TX，再复位进入正常模式；配置完整性不过关则继续维护。协议返回 `reboot_required`，PC允许COM消失后重新枚举。

每种模式有独立的测试PID/描述符版本与稳定USB serial，避免Windows缓存拓扑。开发期使用现有测试VID体系仅用于内部验证，发布时确定合法VID/PID分配。维护模式CDC建议EP0=64、通知IN0x81（8 B）、Bulk OUT0x02和IN0x82（64 B）。这些地址仅在CDC-only模式使用；复合模式需避开现有音频0x01/0x81/0x82、HID及实验0x84，拟用0x85通知和0x06/0x86数据端点，最终由描述符生成器校验。对接口号、IAD、总长度、端点DPRAM占用做实际ELF检查。

## 配网用户流程

1. 将开发板接到Windows PC，进入维护模式，客户端按USB serial识别设备，不固定COM8。
2. 打开“USB网络配置”，显示板型、固件、当前网络状态、已保存SSID（密码只显示已设置）。
3. 点击扫描，显示SSID、RSSI、加密与信道，支持手输隐藏SSID；密码控件默认隐藏且不保存到客户端日志。
4. 选择实际国家/地区、WPA2或显式开放网络、DHCP或已支持的静态参数。
5. 点击“测试连接”：仅在RAM生成候选并试连，界面区分关联失败、地址获取失败和IP冲突。
6. 获得可用地址后显示SSID/IP/网关与确认剩余时间；用户点击“保存”，成功后查询已提交revision。
7. 点击“退出配网”，重新枚举音频；拔下接音频主机，网络客户端发现设备并启动音频。

AP无互联网仍可用于局域网音频；试连成功条件为关联+可用IP+地址冲突检查通过，互联网/DNS不作为强制条件。更换SSID可造成现有网络连接断开，USB通道用于观察整个过程。

## CDC 帧协议草案

不使用串口行文本和stdio。CDC line coding 115200只是主机兼容设置，传输速率由USB决定；不启用1200-baud自动BOOTSEL，打开串口不自动复位设备。

单帧：16 B二进制头 + UTF-8 JSON payload（0..4096 B）+ 4 B CRC32。所有头整数字段小端，网络UABC原有字节序保持不变，两种传输不混用。

| offset | 长度 | 含义 |
| --- | --- | --- |
| 0 | 4 | ASCII `UABP` |
| 4 | 1 | version=1 |
| 5 | 1 | type：1 request、2 response、3 event |
| 6 | 2 | flags，v1必须0 |
| 8 | 4 | request_id，非零；event为0 |
| 12 | 4 | payload_length，最大4096 |
| 16 | N | UTF-8 JSON对象，无BOM、嵌入NUL或重复键 |
| 16+N | 4 | CRC32/ISO-HDLC，覆盖16 B头和payload |

CRC参数为poly=0x04C11DB7（反射实现0xEDB88320），init/xorout=0xFFFFFFFF，refin/refout=true；标准向量`123456789`应得0xCBF43926。CRC防传输/拼帧错误，不提供身份认证或保密。

接收器支持逐字节、半包、多帧粘连；头非法时有界滑动重同步，单帧空闲超时2秒清除部分帧；不根据未知长度分配堆。整个请求最多4116 B。Core 0 RX/TX环各8 KiB，Core 1单次工作帧约4.1 KiB并计入24 KiB预算；响应分片发送，扫描结果分页。发送端一个未完成请求，最多4个未消费事件；溢出报告BUSY/drop计数，不能阻塞USB任务。跨核传递小块带序号，解析在Core 1，不增加两套完整会话缓存。

PC常规命令超时3秒，扫描10秒，试连由异步operation监控最长120秒，提交写入允许10秒并自动查询。相同`request_id+payload_digest`在同一boot内重试返回相同结果；同ID不同payload返回ID_CONFLICT。最多8条控制响应缓存、过期60秒；缓存不保存密码原文。重启后使用boot_id检测旧请求不可重放。

## 命令与错误

以下新命令先只允许维护CDC；网络通道不增加读写Wi-Fi密码能力。命名可与公共配置核心映射，网络旧协议兼容不变。

| 命令 | 输入/输出要点 | 副作用 |
| --- | --- | --- |
| HELLO | 返回protocol、boot_id、device_id、board_model、capabilities | 无 |
| GET_NETWORK_CONFIG | 返回SSID、安全模式、IP策略、revision、password_set | 永不返回密码 |
| WIFI_SCAN_START / WIFI_SCAN_RESULTS | operation_id、cursor、每页最多8项 | 不写Flash，流中BUSY |
| VALIDATE_NETWORK_CONFIG | 校验长度、国家、IP、能力 | 无 |
| PREPARE_NETWORK_CONFIG | base_revision、候选；返回transaction_id | 单事务、RAM中候选 |
| APPLY_NETWORK_CONFIG | transaction_id | 试连候选，不落盘 |
| GET_OPERATION | operation/transaction_id | 返回stage、deadline、失败原因 |
| CONFIRM_NETWORK_CONFIG | 同boot与transaction_id | 停服务协调后提交Flash |
| ROLLBACK_NETWORK_CONFIG | transaction_id | 恢复旧配置并清零候选 |
| FORGET_WIFI | 显式确认字段和当前revision | 清两槽残留凭据，见安全段落 |
| EXIT_MAINTENANCE | 无 | TX排空后重启 |

错误：INVALID_FRAME、BAD_CRC、UNSUPPORTED_VERSION、INVALID_CONFIG、UNSUPPORTED_SECURITY、NOT_SUPPORTED、BUSY、REVISION_CONFLICT、AUTH_FAILED、AP_NOT_FOUND、DHCP_TIMEOUT、IP_CONFLICT、TRANSACTION_EXPIRED、FLASH_VERIFY_FAILED、RESULT_UNKNOWN。错误详情不含密码。

SSID按802.11字节长度校验1..32 B；JSON同时支持用户可读UTF-8 SSID与`ssid_hex`原始字节形式，二者互斥，隐藏/非UTF8 SSID不能用strlen误判。密码采用WPA2 8..63个ASCII字符或显式64位hex PSK输入；开放网络不得残留密码。国家码是白名单值，由驱动能力验证；BSSID可选绑定并验证6字节。IP校验含连续掩码、非组播/回环/网络/广播地址、同子网网关或明确无网关、有效DNS；不支持字段不能静默忽略。

请求示例（是payload，不是可直接发送的完整帧）：

```json
{"op":"PREPARE_NETWORK_CONFIG","boot_id":"current-boot","base_revision":12,"candidate":{"transport":"wifi","ssid":"Lab24G","security":"wpa2_psk","password":"<用户输入，禁止记录>","country":"CN","ipv4":{"mode":"dhcp"}}}
```

64-bit revision和boot标识使用字符串或协议已定义的无损格式，避免JSON浮点丢精度；最终统一与现有协议序列化规则。

## 事务和掉电语义

`IDLE → PREPARED → APPLYING → WAIT_CONFIRM → QUIESCING → COMMITTING → COMMITTED`；任一步失败转`ROLLING_BACK → ROLLED_BACK/RECOVERY_REQUIRED`。

PREPARE验证base_revision，锁住其他通道写配置；候选只在RAM。APPLY停止旧流并失效generation，以候选连接。整个试连最长120秒，地址就绪后确认窗口60秒；超时恢复旧已提交配置，即便旧AP也不可达也不改写Flash。禁止并发TCP配置事务绕过这把锁。

CONFIRM仅在候选有效且处于WAIT_CONFIRM时接受。提交前协调Core 0停止音频、禁止新START、清队列；Core 1停止Wi-Fi服务，避免Flash XIP停顿时驱动/IRQ继续取指。CDC先发 `COMMIT_PENDING` 并确保USB控制器已接收发送任务，再进行擦写；Flash过程中不承诺CDC连续服务。

使用现有`flash_safe_execute`机制，双核初始化lockout、擦写回调与依赖位于SRAM。USB Host可能看到瞬时超时/断连，PC显示“正在保存”，重连后用device_id查询revision/transaction结果。不能简单调用现有 `USB_EMULATION_STOP` 而不管它同时detach整个设备；维护模式需要分离“音频停用”与“CDC运行”，最终选择允许短暂整机USB detach的保存路径并实测重新枚举。

Flash提交成功即配置生效，即使最终回包丢失也不得回滚已经提交的新槽；PC超时先查询，不自动重发具有新ID的写入。掉电后：无有效新提交页则读取旧槽；新提交页/CRC完整则读取新槽。提交成功后重启网络，返回保存状态与新revision。保存后默认仍在维护模式，只有显式EXIT才重启到音频。

## v9 存储草案

沿用双4 KiB槽、单独最后256 B提交页。v9扩充record到2048 B，明确编码，不直接写C结构体；保留原v8 USB/有线字段语义，增加transport、country、SSID长度与32 B值、安全模式、credential类型/长度/64 B值、可选BSSID、无线IPv4策略和last_transaction_id。CRC覆盖声明长度与版本，保留字节写0，独立保存sequence/revision。静态断言payload+header≤2048且record不碰提交页。

有线旧v1–v8升级v9时保留USB名称、格式、IPv4、profile、指示灯；Wi-Fi为空。无线板的新Flash默认空配置，绝不在2 MiB旧地址盲扫并当合法迁移记录。slot地址、板型ID、schema_version共同校验。高版本未知记录只读拒绝写入并进入维护，不当损坏自动擦除。

降级边界：v8固件不能理解v9，可能选择仍存在的旧v8槽；再次保存后可能无v8可读槽。正式回退应先通过维护工具导出不含密码的兼容配置，再刷对应板型旧固件并恢复参数/重新输入密码。禁止把无线16 MiB布局镜像刷回2 MiB有线板。

## 凭据与维护安全

物理USB本地连接为初期配置授权边界，不声称CDC加密。现有免配对网络业务只适用于可信局域网，本次不把新凭据命令暴露到TCP/UDP。PC不缓存密码；固件响应、UART、异常、测试报告均脱敏，transaction回滚或断开后清零RAM候选。

Flash保存WPA凭据可被物理读取；CRC不能保护机密。本期不设计硬编码密钥的“加密”。有物理攻击防护需求时另行设计RP2350安全启动、OTP与密钥生命周期，单独验收，不默认烧不可逆OTP。

FORGET_WIFI普通逻辑删除不足以消除旧槽残留，必须先写无凭据的有效记录，同时提交`forget_pending=1`，再擦除另一槽并核验；随后以无凭据新记录清除pending标记。启动发现pending必须先完成另一槽清理，再允许退出维护模式；断电恢复要继续完成清除。向用户区分“已断开”和“两槽凭据已清除”。清除不得破坏USB名称等保留配置；用故障注入验证每个步骤。用户不确认忘记操作时不能自动擦凭据。

## 同步有线版

共用CDC帧解析、Windows传输、配置事务、双槽实现和测试。W5500版只报告ethernet能力，Wi-Fi扫描/凭据写入返回NOT_SUPPORTED，CDC提供DHCP/静态IP的本地配置；原UDP恢复保留。有线板Flash仍2 MiB、LED仍GPIO25、网络仍硬件socket。

Windows在现有客户端新增可选服务 `UsbProvisioningTransport` 与页面/ViewModel，协议库不依赖UI；先提供CLI用于自动化，再接UI。界面状态覆盖无设备、维护模式、扫描、试连、确认倒计时、保存中、重连查询与成功/失败，不能只显示“串口已连接”。默认值、持久设置与帮助文档同步。Android USB Host配网作为后续扩展，不因Android现有网络客户端存在就宣称支持。
