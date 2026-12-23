#include "ota_update.h"
#include <string.h>
#include <stdatomic.h>
#include "ota/ota_platform.h"
#include "uab_crypto.h"
#include "uab_indicator.h"
#include "pico/bootrom.h"
#include "boot/picobin.h"
#include "boot/picoboot_constants.h"
#include "hardware/flash.h"
#include "mbedtls/sha256.h"
#include "uECC.h"
#include "ota_public_key.h"

#define FIRST_SLOT 0x2000u
#define CHUNK_BYTES 2048u
#define SIGNED_BYTES 48u
#define HEADER_BYTES (SIGNED_BYTES + 64u)
#define BUILD_VERSION ((UAB_VERSION_MAJOR << 16) | (UAB_VERSION_MINOR << 8) | UAB_VERSION_PATCH)
_Static_assert(FIRST_SLOT + 2 * SLOT_BYTES <= OTA_STORAGE_END, "OTA overlaps persistent data");
_Static_assert(SLOT_BYTES % FLASH_SECTOR_SIZE == 0, "OTA slots must align to erase sectors");
_Static_assert(FLASH_SECTOR_SIZE == 2 * CHUNK_BYTES, "Chunks must divide erase sectors");
_Static_assert(uECC_BYTES == 32 && uECC_CURVE == uECC_secp256r1, "OTA signature must use P-256");

// Core 1 owns the transfer. The ROM also needs one sector of scratch for a trial buy.
static _Alignas(4) uint8_t first_sector[FLASH_SECTOR_SIZE], chunk[CHUNK_BYTES];
static int owner = -1;
static uint32_t slot_offset, size, received;
static uint64_t deadline, reboot_at;
static atomic_bool reboot_requested;
static uint8_t expected_digest[32];
static mbedtls_sha256_context hash;

static int nibble(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    return -1;
}

static bool decode(const char *hex, uint8_t *out, unsigned bytes) {
    if (!hex || strlen(hex) != 2u * bytes) return false;
    for (unsigned i = 0; i < bytes; ++i) {
        int high = nibble(hex[2*i]), low = nibble(hex[2*i+1]);
        if (high < 0 || low < 0) return false;
        out[i] = (uint8_t)((high << 4) | low);
    }
    return true;
}

bool ota_trial_pending(void) {
    boot_info_t info;
    return rom_get_boot_info(&info) && (info.tbyb_and_update_info & BOOT_TBYB_AND_UPDATE_FLAG_BUY_PENDING);
}

static atomic_bool waiting_for_trial;
static bool usb_initialized;
void ota_prepare_trial(bool usb_ok) {
    usb_initialized = usb_ok;
    atomic_store(&waiting_for_trial, ota_trial_pending());
}
bool ota_waiting_for_trial(void) { return atomic_load(&waiting_for_trial); }
void ota_confirm_trial(bool network_ok) {
    if (ota_waiting_for_trial() && usb_initialized && network_ok && uab_board_flash_valid() &&
        rom_explicit_buy(first_sector, sizeof(first_sector)) == 0) atomic_store(&waiting_for_trial, false);
}

int ota_inspect_slot(const char **reason) {
    boot_info_t info;
    *reason = "FLASH_UNAVAILABLE";
    if (UAB_USB_ONLY || !uab_board_flash_valid()) return -1;
    *reason = "BOOT_INFO";
    if (!rom_get_boot_info(&info)) return -1;
    *reason = "UNPARTITIONED";
    if (info.partition != 0 && info.partition != 1) return -1;
    *reason = "PARTITION_PAIR";
    if (rom_get_b_partition(0) != 1) return -1;
    for (unsigned i = 0; i < 2; ++i) {
        uint32_t table[3];
        uint32_t flags = PT_INFO_PARTITION_LOCATION_AND_FLAGS | PT_INFO_SINGLE_PARTITION;
        *reason = "PARTITION_INFO";
        if (rom_get_partition_table_info(table, 3, flags | (i << 24)) != 3 ||
            !(table[0] & PT_INFO_PARTITION_LOCATION_AND_FLAGS)) return -1;
        uint32_t first = (table[1] >> PICOBIN_PARTITION_LOCATION_FIRST_SECTOR_LSB) & 0x1fff;
        uint32_t last = (table[1] >> PICOBIN_PARTITION_LOCATION_LAST_SECTOR_LSB) & 0x1fff;
        *reason = "PARTITION_BOUNDS";
        if (first * FLASH_SECTOR_SIZE != FIRST_SLOT + i * SLOT_BYTES ||
            last + 1 != first + SLOT_BYTES / FLASH_SECTOR_SIZE) return -1;
    }
    *reason = "XIP_MAPPING";
    if (rom_flash_runtime_to_storage_addr(XIP_BASE) != XIP_BASE + FIRST_SLOT + info.partition * SLOT_BYTES) return -1;
    *reason = "OK";
    return info.partition;
}

bool ota_busy(void) { return owner >= 0 || ota_reboot_pending(); }
bool ota_reboot_pending(void) { return atomic_load(&reboot_requested); }

void ota_disconnect(unsigned socket) {
    if (owner != (int)socket) return;
    owner = -1;
    uab_indicator_set_flashing(ota_reboot_pending());
    mbedtls_sha256_free(&hash);
    usb_runtime_resume_after_flash();
}

void ota_poll(uint64_t now_ms) {
    if (owner >= 0 && now_ms >= deadline) ota_disconnect((unsigned)owner);
    if (ota_reboot_pending() && now_ms >= reboot_at) {
        rom_reboot(REBOOT2_FLAG_REBOOT_TYPE_FLASH_UPDATE | REBOOT2_FLAG_NO_RETURN_ON_SUCCESS,
                   1, XIP_BASE + slot_offset, 0);
        atomic_store(&reboot_requested, false); // ROM rejected the reboot.
        uab_indicator_set_flashing(false);
    }
}

// rom_flash_op handles Core 0 lockout and checks physical partition permissions.
static bool flash_op(unsigned op, uint32_t offset, unsigned bytes, uint8_t *data) {
    if (offset > SLOT_BYTES || bytes > SLOT_BYTES - offset) return false;
    cflash_flags_t flags = {.flags = (op << CFLASH_OP_LSB) |
        (CFLASH_SECLEVEL_VALUE_SECURE << CFLASH_SECLEVEL_LSB) |
        (CFLASH_ASPACE_VALUE_STORAGE << CFLASH_ASPACE_LSB)};
    return rom_flash_op(flags, XIP_BASE + slot_offset + offset, bytes, data) == 0;
}

static const uint8_t *flash_bytes(uint32_t offset) {
    return (const uint8_t *)(XIP_NOCACHE_NOALLOC_NOTRANSLATE_BASE + slot_offset + offset);
}

const char *ota_begin(unsigned socket, const char *header_hex, uint64_t now_ms) {
    return ota_begin_signed(socket, header_hex, now_ms, false);
}

const char *ota_begin_signed(unsigned socket, const char *header_hex, uint64_t now_ms, bool restore_older) {
    if (ota_busy()) return "OTA_BUSY";
    const char *layout;
    int active = ota_inspect_slot(&layout);
    if (active < 0) return "OTA_LAYOUT";
    uint8_t header[HEADER_BYTES], digest[32];
    if (!decode(header_hex, header, sizeof(header)) || memcmp(header, OTA_MAGIC, 8)) return "OTA_MODEL";
    uint32_t length, version;
    memcpy(&length, header + 8, 4);
    memcpy(&version, header + 12, 4);
    if (length < FLASH_SECTOR_SIZE || length > SLOT_BYTES || length % FLASH_PAGE_SIZE) return "OTA_SIZE";
    if (version > 0xffffff || (version < BUILD_VERSION) != restore_older) return "OTA_VERSION";
    uab_sha256(header, SIGNED_BYTES, digest);
    if (!uECC_verify(ota_public_key, digest, header + SIGNED_BYTES)) return "OTA_SIGNATURE";
    if (!usb_runtime_pause_for_flash()) return "OTA_USB_BUSY";
    flash_devinfo_set_cs_size(0, OTA_FLASH_SIZE);
    owner = (int)socket;
    uab_indicator_set_flashing(true);
    slot_offset = FIRST_SLOT + (1u - (unsigned)active) * SLOT_BYTES;
    size = length;
    received = 0;
    deadline = now_ms + 15000;
    memcpy(expected_digest, header + 16, sizeof(expected_digest));
    mbedtls_sha256_init(&hash);
    if (mbedtls_sha256_starts(&hash, 0) ||
        !flash_op(CFLASH_OP_VALUE_ERASE, 0, FLASH_SECTOR_SIZE, NULL)) {
        ota_disconnect(socket);
        return "OTA_FLASH";
    }
    return NULL;
}

const char *ota_write(unsigned socket, int offset, const char *data_hex, uint64_t now_ms) {
    if (owner != (int)socket) return "OTA_SESSION";
    unsigned count = size - received;
    if (count > CHUNK_BYTES) count = CHUNK_BYTES;
    if (offset < 0 || (uint32_t)offset != received || !count || !decode(data_hex, chunk, count))
        return "OTA_OFFSET";
    const uint8_t *readback = chunk;
    if (received < FLASH_SECTOR_SIZE) {
        memcpy(first_sector + received, chunk, count);
    } else {
        if ((received % FLASH_SECTOR_SIZE == 0 &&
             !flash_op(CFLASH_OP_VALUE_ERASE, received, FLASH_SECTOR_SIZE, NULL)) ||
            !flash_op(CFLASH_OP_VALUE_PROGRAM, received, count, chunk) ||
            memcmp(flash_bytes(received), chunk, count)) {
            ota_disconnect(socket);
            return "OTA_FLASH";
        }
        readback = flash_bytes(received);
    }
    if (mbedtls_sha256_update(&hash, readback, count)) {
        ota_disconnect(socket);
        return "OTA_HASH";
    }
    received += count;
    deadline = now_ms + 15000;
    return NULL;
}

const char *ota_finish(unsigned socket, uint64_t now_ms) {
    if (owner != (int)socket) return "OTA_SESSION";
    if (received != size) return "OTA_INCOMPLETE";
    uint8_t digest[32];
    const char *error = NULL;
    if (mbedtls_sha256_finish(&hash, digest) || !uab_equal(digest, expected_digest, 32)) error = "OTA_HASH";
    else if (!flash_op(CFLASH_OP_VALUE_PROGRAM, 0, FLASH_SECTOR_SIZE, first_sector) ||
             memcmp(flash_bytes(0), first_sector, FLASH_SECTOR_SIZE)) error = "OTA_FLASH";
    else {
        reboot_at = now_ms + 900; // Allow the existing TCP control reply to drain.
        atomic_store(&reboot_requested, true);
    }
    ota_disconnect(socket);
    return error;
}
