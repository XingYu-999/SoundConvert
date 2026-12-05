# Android 客户端开发预览

当前版本：`0.1.0-dev`，记录日期：2026-10-23。使用 Kotlin、Jetpack Compose 和 Android 原生音频接口，按 [手机 UI 设计](../docs/android-client/01-UI设计.md) 实现。当前是可构建、可安装的开发预览，完整功能及物理音频验收尚未完成。

当前实施范围、Mi 10 实测结果与待办以 [实施与 Mi 10 验收](../docs/android-client/实施与Mi10验收.md) 为准；[完整设计方案](../docs/android-client/README.md) 保留初始设计基线，不代表所有功能已经完成。

## 构建与安装

用 Android Studio 打开本目录，安装工程要求的 Android SDK 37，并让 IDE 使用其 JBR 25。`local.properties` 的 `sdk.dir` 应指向本机 SDK；该文件属于本机配置，不提交仓库。Gradle Wrapper 使用 9.6.0，工程声明 AGP 9.4.1、Compose 插件 2.2.10；Java 源码/字节码兼容目标 11 与运行 Gradle 的 JVM 版本是两件事。

从仓库根目录执行：

```powershell
# 默认只构建、跑 JVM 测试及 Lint，不访问手机。
.\scripts\Verify-Mi10.ps1 -BuildOnly

# 使用唯一在线 Mi 10；先在手机上解锁并允许 USB 调试、USB 安装。
.\scripts\Verify-Mi10.ps1 -RunDevice

# 多台 Mi 10 在线时明确指定序列号；仍会核实目标机型。
.\scripts\Verify-Mi10.ps1 -RunDevice -Serial '<adb devices -l 中的 Mi 10 序列号>'

# SDK/JBR 安装在其他位置时显式传入。
.\scripts\Verify-Mi10.ps1 -BuildOnly -AndroidSdkRoot 'C:\Android\Sdk' -JavaHome 'C:\Program Files\Android\Android Studio\jbr'
```

脚本依次执行 `:app:assembleDebug`、`:app:testDebugUnitTest`、`:app:lintDebug`；`-RunDevice` 另外构建测试 APK，再用明确指定序列号的 `adb install -r -t` 安装主包和测试包，直接执行 `adb shell am instrument -w -r`。安装不加自动授权参数 `-g`，以适配本次 MIUI 限制。脚本逐项配对 instrumentation 的开始/完成状态，要求无失败、跳过或未结束测试，最终 `OK (N tests)`、声明数量和实际数量一致，并且包含导航和 AudioTrack 两类业务测试。它据本次输出生成 `instrumentation-results.xml` 与 `instrumentation-status.json`，不将旧 AGP 真机 XML 当作本次证据。

脚本只为当前进程清理 PATH 中异常引号、设置 JBR/SDK 与 `ANDROID_SERIAL`，结束后还原，不修改系统环境变量。Gradle 使用 `--no-daemon`。任何必要步骤失败都会返回非零退出码，原始日志、设备信息、APK SHA256、测试报告保存在 `artifacts/android-mi10/verification/<本次运行>/`。开发预览已在 Mi 10 安装启动并通过原 3 项 UI 测试；冻结源码后的完整真机回归尚未通过，最新状态见验收记录。

Debug APK 位于 `app/build/outputs/apk/debug/app-debug.apk`。包名为 `com.example.soundconvertclient`，这是当前开发标识，尚未作为正式发布标识冻结。设备测试会更新该包及其测试包，需要手机允许安装。USB 安装或 ADB 输入被 MIUI 拦截时，在手机开发者选项核对“USB 安装”和“USB 调试（安全设置）”，并允许安装提示；脚本不会代替用户修改这些设置。

导航测试有“启动时未获麦克风权限”的前置条件；脚本会在测试前停止本开发包，通过 `dumpsys package` 只读核对其 `RECORD_AUDIO` 当前未授权，不修改权限、不启动录音。如果已授权，先在手机应用权限设置中关闭本开发包的麦克风，再重新运行测试。脚本保留 App 数据，并只读检查配置：存在未完成事务时要求先处理；保存过最近设备且自动连接开启时要求先在 App 设置关闭该选项，以免测试启动自动接入真实板卡。为处理 MIUI 对测试包后台拉起 Activity 的限制，脚本先通过正常 shell 启动主程序；如手机询问是否允许测试包启动主程序，请在手机上确认。真机测试使用独立的本机协议替身，不连接开发板、不修改板卡配置。测试通过也不能代替开发板、真实音源、Host 录音与物理延迟验收。

## 使用方式

1. 手机和开发板接入同一局域网。打开“声卡”，选择实际 Wi-Fi/有线网络，再搜索设备；也可填写开发板实际 IPv4 和 TCP 端口（默认 49161）手动连接。
2. 连接后核对设备身份、固件、管理/只读状态。管理连接按当前逻辑尝试建立 PCM 监听；未收到有效音源时显示等待。开启监听不会隐式启动已停止的 USB 模拟。
3. “工作台”的监听和麦克风是两条独立链路。只有点击启用麦克风、获得系统授权后才采集；进入页面、重连和重建界面均不构成采集授权。
4. “输出与稳定性”区分手机媒体音量、本应用增益和软件缓冲上限；40 ms 只是软件队列上限，不是物理端到端延迟。
5. USB/网络配置须核对中断提示和事务结果。遇到未结束事务，先查询原设备，再明确确认或回滚；TCP 不可达时，已有网络事务可走 UABD 广播查询/确认/回滚。广播仅限选定局域网且依赖 AP 转发，真实板卡仍待验收；无 IP 设备的首次完整配置流程尚未补齐。不要把“试用中”当作已保存。
6. “设置 → 停止并退出”用于释放连接、采集、输出和服务。返回桌面的后台行为由设置控制，仍需完成锁屏与长时验收。

“界面演示”只供离线看稿，示例数据会有明确标识，并与真实连接互斥。演示截图和有效包示例不作为音频验收证据。尚未实现的高级能力在界面中明确提示；固件页目前只选择并校验 UF2，不能执行 OTG 写入。

事务恢复还有一个明确限制：如果 `PREPARE_CONFIG` 已被板端受理，但回复在客户端取得 `transaction_id` 前丢失，当前尚无本地事务 ID 可用于恢复，不能依靠现有日志定位这次准备。此时不要直接重提或确认，应先重新读取原设备状态、核对已保存配置，并等待固件释放或超时清理该准备，再决定下一步。

## 源码入口

| 位置 | 职责 |
| --- | --- |
| `app/src/main/java/com/example/soundconvertclient/MainActivity.kt` | 权限、文件选择、诊断导出与 Compose 入口 |
| `ui/BridgeApp.kt` | 工作台/声卡/诊断/设置四主导航及详情页 |
| `session/BridgeController.kt` | 设备身份、连接、独立音频生命周期与配置事务 |
| `session/BridgeSessionService.kt` | 前台服务、持续状态通知与停止入口 |
| `protocol/Wire.kt`、`ControlClient.kt` | UABD、UABC、严格 JSON 与控制连接 |
| `protocol/NetworkRecovery.kt` | 已有网络事务的 UABD 广播查询、确认与回滚，校验设备身份与事务 |
| `audio/AudioWire.kt`、`AndroidAudio.kt` | PCM UABA/UABM、有限缓冲、AudioTrack/AudioRecord |
| `protocol/Uf2.kt` | RP2350 Arm-S UF2 结构、地址边界与 SHA256 校验 |
| `app/src/test/.../ProtocolTest.kt` | 独立协议/PCM/UF2 JVM 测试 |
| `app/src/test/.../audio/AudioReliabilityTest.kt` | 有限音频缓冲、重排、代次与格式边界测试 |
| `app/src/test/.../SessionPolicyTest.kt` | 配置、会话、事务及广播恢复向量测试 |
| `app/src/androidTest/.../NavigationTest.kt` | 真机导航、输入门控与生命周期 UI 测试 |
| `app/src/androidTest/.../AudioLoopbackTest.kt` | 手机本机协议替身和真实 AudioTrack 路径测试 |

表中 `ui/`、`session/`、`protocol/`、`audio/` 均相对 `app/src/main/java/com/example/soundconvertclient/`。设计中的 DSP、IMA ADPCM、XOR4 FEC、ASRC/漂移补偿、实验时钟辅助和 USB OTG 固件写入仍待实现；UABD 广播已有事务恢复已实现，无 IP 首次配置完整流程仍欠缺。Android 13 Mi 10 的结果不能推导 API 37 权限行为或其他手机兼容性。
