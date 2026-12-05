# 无线工程离线验证

从仓库根目录运行 `python SoundConvertBoardWireless/tools/run_validation.py --offline`。固件使用Pico SDK/Arm GNU，C宿主检查使用Visual Studio C++工具链，客户端为.NET 10，L0资料校验另需pypdf。

Run-HostChecks.ps1直接编译Wireless生产源，包含USB/HID/麦克风/启动维护策略、v1-v9迁移、逐页断电与FORGET恢复、UABP所有切分点/CRC/噪声/超时、实际配网分派和事务、RAW后端pbuf链/PCB上限/ERR_MEM/队列/STA状态，以及继承的音频/FEC/ADPCM/JSON算法回归。

硬件边界fake只替代USB、NOR、Wi-Fi/lwIP API，不将模型检查当实板。旧clock/W5500算法测试不表示这些模块参加无线链接。固件ELF中的模板与实际生产profile构建器联合验证48k16正常模式无CDC；维护配置的PID、IAD、接口和端点另从ELF检查。test_artifacts.py覆盖UF2错误板型、越界、缺块、重复和错误family。

Windows窗口测试使用实际Avalonia Window，保存780x850和660x650截图，检查密码遮蔽、无设备禁用写入和固定底部操作按钮。没有板卡时不执行串口或真实固件传输。JSON/JUnit将L4/L5列为SKIP；--hil只生成待验收报告并返回2，不伪造HIL执行。
