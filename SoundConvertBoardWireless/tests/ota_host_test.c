// Runs the production receiver, ECDSA verifier and SHA-256 over the actual release package.
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "../ota/ota_update.c"

uint8_t simulated_flash[UAB_FLASH_BYTES];
static unsigned boot_slot, writes, requested_boot, layout_error, corrupt_readback;
static bool paused, trial;
static bool flashing;
void uab_indicator_set_flashing(bool active) { flashing = active; }
static uint8_t package[HEADER_BYTES + SLOT_BYTES];
static char header_hex[2 * HEADER_BYTES + 1], chunk_hex[2 * CHUNK_BYTES + 1];
bool uab_board_flash_valid(void) { return true; }
bool usb_runtime_pause_for_flash(void) { assert(!paused); return paused = true; }
void usb_runtime_resume_after_flash(void) { assert(paused); paused = false; }
bool rom_get_boot_info(boot_info_t *info) {
    info->partition = (int)boot_slot;
    info->tbyb_and_update_info = trial ? BOOT_TBYB_AND_UPDATE_FLAG_BUY_PENDING : 0;
    return true;
}
int rom_get_b_partition(unsigned a) { assert(a == 0); return 1; }
int rom_get_partition_table_info(uint32_t *out, unsigned words, uint32_t flags) {
    assert(words == 3);
    unsigned first = (FIRST_SLOT + (flags >> 24) * SLOT_BYTES) / FLASH_SECTOR_SIZE;
    out[0] = flags & 0xffffff;
    out[1] = first + layout_error + ((first + SLOT_BYTES / FLASH_SECTOR_SIZE - 1) << PICOBIN_PARTITION_LOCATION_LAST_SECTOR_LSB);
    return 3;
}
intptr_t rom_flash_runtime_to_storage_addr(uintptr_t addr) { return addr + FIRST_SLOT + boot_slot * SLOT_BYTES; }
void flash_devinfo_set_cs_size(unsigned cs, unsigned size) { assert(!cs && size == FLASH_DEVINFO_SIZE_16M); }
int rom_explicit_buy(uint8_t *buffer, uint32_t bytes) { assert(buffer && bytes == 4096); trial = false; return 0; }
int rom_reboot(uint32_t flags, uint32_t delay, uint32_t base, uint32_t unused) {
    assert(flags & REBOOT2_FLAG_REBOOT_TYPE_FLASH_UPDATE);
    requested_boot = base;
    return 0;
}
int rom_flash_op(cflash_flags_t flags, uintptr_t addr, uint32_t bytes, uint8_t *data) {
    unsigned base = FIRST_SLOT + (1 - boot_slot) * SLOT_BYTES;
    unsigned offset = (unsigned)(addr - XIP_BASE);
    assert(paused && flashing && offset >= base && offset + bytes <= base + SLOT_BYTES);
    assert((flags.flags & CFLASH_ASPACE_BITS) == CFLASH_ASPACE_VALUE_STORAGE);
    ++writes;
    if ((flags.flags >> CFLASH_OP_LSB) == CFLASH_OP_VALUE_ERASE) {
        assert(offset % FLASH_SECTOR_SIZE == 0 && bytes == FLASH_SECTOR_SIZE);
        memset(simulated_flash + offset, 0xff, bytes);
    } else {
        assert(offset % FLASH_PAGE_SIZE == 0 && bytes % FLASH_PAGE_SIZE == 0);
        for (unsigned i = 0; i < bytes; ++i) simulated_flash[offset+i] &= data[i];
        if (corrupt_readback) simulated_flash[offset] ^= 1;
    }
    return 0;
}
static void hex(char *out, const uint8_t *data, unsigned bytes) {
    const char alphabet[] = "0123456789abcdef";
    for (unsigned i = 0; i < bytes; ++i) {
        *out++ = alphabet[data[i] >> 4];
        *out++ = alphabet[data[i] & 15];
    }
    *out = 0;
}
static void run_transfer(unsigned length, bool change_payload, bool restore) {
    assert(!ota_begin_signed(2, header_hex, 0, restore));
    assert(ota_begin(6, header_hex, 0));
    assert(ota_finish(2, 0));
    for (unsigned at = 0; at < length; at += CHUNK_BYTES) {
        unsigned bytes = length - at < CHUNK_BYTES ? length - at : CHUNK_BYTES;
        hex(chunk_hex, package + HEADER_BYTES + at, bytes);
        if (at == 0 && change_payload) chunk_hex[0] = chunk_hex[0] == '0' ? '1' : '0';
        assert(!ota_write(2, (int)at, chunk_hex, at));
        assert(flash_bytes(0)[0] == 0xff);
    }
    if (change_payload) {
        assert(!strcmp(ota_finish(2, length), "OTA_HASH"));
        assert(!ota_busy() && flash_bytes(0)[0] == 0xff);
    } else {
        assert(!ota_finish(2, length));
        assert(!memcmp(flash_bytes(0), package + HEADER_BYTES, length));
        ota_poll(length + 1000);
        assert(requested_boot == XIP_BASE + FIRST_SLOT + (1 - boot_slot) * SLOT_BYTES);
    }
    assert(!paused);
}
int main(int argc, char **argv) {
    assert(argc == 2 || (argc==3 && !strcmp(argv[2],"--restore")));
    FILE *file = fopen(argv[1], "rb");
    assert(file);
    size_t total = fread(package, 1, sizeof(package), file);
    assert(total >= HEADER_BYTES + FLASH_SECTOR_SIZE && fgetc(file) == EOF);
    fclose(file);
    unsigned length = (unsigned)total - HEADER_BYTES;
    hex(header_hex, package, HEADER_BYTES);
    if(argc==3){
        assert(!strcmp(ota_begin(2,header_hex,0),"OTA_VERSION") && writes==0);
        header_hex[2*SIGNED_BYTES]=header_hex[2*SIGNED_BYTES]=='a'?'b':'a';
        assert(!strcmp(ota_begin_signed(2,header_hex,0,true),"OTA_SIGNATURE") && writes==0);
        hex(header_hex,package,HEADER_BYTES);
        run_transfer(length,true,true);
        run_transfer(length,false,true);
        puts("PASS: newer simulated board rejects ordinary downgrade, authenticates explicit signed restore and verifies older image in alternate slot");
        return 0;
    }
    assert(!strcmp(ota_begin_signed(2,header_hex,0,true),"OTA_VERSION"));
    trial = true; ota_prepare_trial(true); ota_confirm_trial(false); assert(trial && ota_waiting_for_trial());
    ota_confirm_trial(true); assert(!trial && !ota_waiting_for_trial());
    layout_error = 1; assert(ota_begin(2, header_hex, 0)); layout_error = 0;
    header_hex[2 * SIGNED_BYTES] = header_hex[2 * SIGNED_BYTES] == 'a' ? 'b' : 'a';
    assert(!strcmp(ota_begin(2, header_hex, 0), "OTA_SIGNATURE"));
    hex(header_hex, package, HEADER_BYTES);
    header_hex[8] = '0'; assert(!strcmp(ota_begin(2, header_hex, 0), "OTA_MODEL"));
    assert(writes == 0);
    hex(header_hex, package, HEADER_BYTES);
    assert(!ota_begin(2, header_hex, 0));
    assert(ota_write(6, 0, "", 0) && ota_write(2, 1, "", 0));
    ota_poll(15000); assert(!paused && !ota_busy());
    assert(!ota_begin(2, header_hex, 0)); ota_disconnect(2); assert(!paused);
    assert(!ota_begin(2, header_hex, 0));
    hex(chunk_hex, package + HEADER_BYTES, CHUNK_BYTES);
    assert(!ota_write(2, 0, chunk_hex, 1) && !ota_write(2, CHUNK_BYTES, chunk_hex, 2));
    corrupt_readback = 1;
    assert(!strcmp(ota_write(2, FLASH_SECTOR_SIZE, chunk_hex, 3), "OTA_FLASH"));
    corrupt_readback = 0; assert(!ota_busy());
    run_transfer(length, true,false);
    run_transfer(length, false,false);
    boot_slot = 1;
    run_transfer(length, false,false);
    puts("PASS: actual signed OTA package, A/B writes, wrong layout/model/signature, interruption, readback, SHA, trial and reboot target");
    return 0;
}
