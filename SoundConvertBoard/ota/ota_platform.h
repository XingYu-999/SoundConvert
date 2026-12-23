#pragma once
#include <stdbool.h>
#define UAB_FLASH_BYTES (2u * 1024u * 1024u)
#define SLOT_BYTES 0xfd000u
#define OTA_STORAGE_END (UAB_FLASH_BYTES - 16384u)
#define OTA_FLASH_SIZE FLASH_DEVINFO_SIZE_2M
#define OTA_MAGIC "SCF1W550"

void wired_ota_init(void);
bool uab_board_flash_valid(void);
bool usb_runtime_pause_for_flash(void);
void usb_runtime_resume_after_flash(void);
