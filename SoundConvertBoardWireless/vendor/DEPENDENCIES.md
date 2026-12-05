# 无线固件依赖与分发资料

精确commit和关键文件SHA256见 [dependencies-lock.json](dependencies-lock.json)。CMake在configure时运行tools/check_dependencies.py，拒绝SDK/子模块/补丁漂移。

| 组件 | 当前使用 | 许可证材料 |
| --- | --- | --- |
| Pico SDK 2.3.1 | RP2350、PIO、双核、安全Flash、UART、watchdog | licenses/Pico-SDK-LICENSE.TXT |
| lwIP | NO_SYS RAW、IPv4、TCP/UDP、DHCP、ARP、ACD | licenses/lwIP-COPYING |
| cyw43-driver | RM2/CYW43439 STA poll、无线blob/NVRAM | licenses/CYW43-LICENSE、licenses/CYW43-LICENSE.RP |
| BTstack | Bluetooth Classic、SDP、RFCOMM 和配对记录 | licenses/BTstack-LICENSE、licenses/BTstack-LICENSE.RP |
| Bluedroid SBC encoder | UDP 播放流的 SBC 编码，使用 SDK 的 `lib/btstack/3rd-party/bluedroid/encoder` | Apache-2.0，Copyright 1999–2012 Broadcom Corporation |
| TinyUSB | 锁定2f675abdd182163d03d4b25b47ad03497da23b1a，附tinyusb-feedback-diagnostics.patch | licenses/TinyUSB-LICENSE |
| cJSON | 本地exact-numbers补丁、16层、固定arena | cJSON/LICENSE |
| Mbed TLS | SDK子模块，仅SHA256/constant-time/platform_util | SDK lib/mbedtls中的LICENSE文件 |

CYW43的LICENSE和适用于Raspberry Pi半导体的LICENSE.RP原文一并归档；固件blob取自锁定driver的firmware/w43439A0_7_95_49_00_combined.h，NVRAM为wifi_nvram_43439.h，均记录哈希。蓝牙共存镜像使用 wb43439A0 无线固件和 cyw43_btfw_43439 蓝牙补丁。

ioLibrary_Driver、uab_dhcp.c和W5500时钟SPI源是初始复制留下的参考，本无线目标不编译。它们的许可证和补丁保留，但不能据此声称无线具有硬件socket或SENDOK。构建不下载浮动master，不更换原有线依赖。

所有离线通过记录都不替代实板时序、射频、Flash掉电或音频验收。
