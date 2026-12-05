# RP2350B-Plus-W 官方资料归档

获取日期：2026-10-24。原件仅作为开发参考；示例未运行、UF2未烧写。

| 本地文件 | 字节数 | 官方来源 |
| --- | --- | --- |
| [waveshare-wiki.html](waveshare-wiki.html) | 86477 | [来源](https://www.waveshare.net/wiki/RP2350B-Plus-W) |
| [RP2350B-Plus-W.pdf](RP2350B-Plus-W.pdf) | 69628 | [来源](https://www.waveshare.net/w/upload/c/cd/RP2350B-Plus-W.pdf) |
| [RP2350B-Plus-W.zip](RP2350B-Plus-W.zip) | 1365896 | [来源](https://www.waveshare.net/w/upload/3/3e/RP2350B-Plus-W.zip) |
| [rp2350-datasheet.pdf](rp2350-datasheet.pdf) | 11094994 | [来源](https://datasheets.raspberrypi.com/rp2350/rp2350-datasheet.pdf) |
| [hardware-design-with-rp2350.pdf](hardware-design-with-rp2350.pdf) | 8543080 | [来源](https://datasheets.raspberrypi.com/rp2350/hardware-design-with-rp2350.pdf) |
| [pico-c-sdk.pdf](pico-c-sdk.pdf) | 6297830 | [来源](https://datasheets.raspberrypi.com/pico/raspberry-pi-pico-c-sdk.pdf) |
| [radio-module-2-datasheet.pdf](radio-module-2-datasheet.pdf) | 3450139 | [来源](https://pip-assets.raspberrypi.com/categories/1216-raspberry-pi-radio-module-2/documents/RP-008943-DS-6-Radio%20Module%202%20Datasheet.pdf) |

全部7项已下载并记录SHA256；PDF已解析、ZIP已逐项CRC检查。详见[下载清单](download-manifest.json)。RM2手册官方链接实际重定向到DS-7版，精确final_url已保留。

## 使用入口

- [开发设计方案](../../SoundConvertBoardWireless/TODO/README.md)
- [原理图预览](schematic-preview.png)，由原PDF生成；引脚和网络以PDF为准。
- [官方板型头文件](example-source/C/boards/waveshare_rp2350b_plus_w.h)
- [Wi-Fi示例CMake](example-source/C/02-WIFI/CMakeLists.txt)
- [Wi-Fi扫描示例](example-source/C/02-WIFI/picow_wifi_scan.c)

example-source仅从官方ZIP提取C/H/CMake用于审阅，保留原许可证注释；完整工程及示例UF2在ZIP中。不要将参考源码目录视为可独立构建项目。示例头的VSYS引脚与原理图不一致，详见方案；不覆盖本机SDK。

## 更新与校验

在仓库根目录运行 `python datasheet/RP2350B-Plus-W/download_sources.py` 重新获取原件（会更新同名原件及manifest）；需要网络访问。更新后重新提取预览/参考源码并审查差异，原始下载manifest不覆盖派生材料哈希。运行 `python SoundConvertBoardWireless/TODO/validate_delivery.py` 校验当前交付。

派生文件由[derived-manifest.json](derived-manifest.json)记录哈希。官方动态URL可能更新，校验只能证明当前归档未被改动，不代表官方长期版本签名。HTML仅离线源快照，引用的站外图片未全量镜像。

未额外下载通用IDE安装包、MicroPython工具或大量无关例程；首期使用已有Pico SDK C/C++与TinyUSB。第三方资料仍受原作者许可证约束，公开发布前保留出处并核对再分发条件。
