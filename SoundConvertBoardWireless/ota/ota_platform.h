#pragma once
#include "board/board_config.h"
#include "usb/usb_runtime.h"
#define SLOT_BYTES 0x100000u
#define OTA_STORAGE_END (UAB_FLASH_BYTES - 16384u)
#define OTA_FLASH_SIZE FLASH_DEVINFO_SIZE_16M
#define OTA_MAGIC "SCF1WIFI"
