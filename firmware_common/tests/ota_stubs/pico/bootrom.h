#pragma once

#include <stdint.h>
#include <stdbool.h>
#include "boot/picobin.h"
#include "boot/bootrom_constants.h"
extern uint8_t simulated_flash[];
#define XIP_BASE 0x10000000u
#define XIP_NOCACHE_NOALLOC_NOTRANSLATE_BASE ((uintptr_t)simulated_flash)
typedef struct { int partition; uint8_t tbyb_and_update_info; } boot_info_t;
bool rom_get_boot_info(boot_info_t *info);
int rom_get_b_partition(unsigned a);
int rom_get_partition_table_info(uint32_t *out, unsigned words, uint32_t flags);
intptr_t rom_flash_runtime_to_storage_addr(uintptr_t address);
int rom_reboot(uint32_t flags, uint32_t delay, uint32_t base, uint32_t unused);
int rom_explicit_buy(uint8_t *buffer, uint32_t bytes);
int rom_flash_op(cflash_flags_t flags, uintptr_t address, uint32_t bytes, uint8_t *data);
