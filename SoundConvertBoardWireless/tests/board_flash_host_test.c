#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "../board/board_config.h"
#include "hardware/flash.h"
#include "hardware/sync.h"

static uint32_t simulated_id;
static bool irq_disabled;

uint32_t save_and_disable_interrupts(void) {
    assert(!irq_disabled);
    irq_disabled = true;
    return 1;
}

void restore_interrupts(uint32_t state) {
    assert(irq_disabled && state == 1);
    irq_disabled = false;
}

void flash_do_cmd(const uint8_t *tx, uint8_t *rx, size_t count) {
    const uint8_t command[] = {0x9f, 0, 0, 0};
    assert(irq_disabled && count == sizeof(command) && memcmp(tx, command, count) == 0);
    rx[0] = 0xff;
    rx[1] = (uint8_t)(simulated_id >> 16);
    rx[2] = (uint8_t)(simulated_id >> 8);
    rx[3] = (uint8_t)simulated_id;
}

static void check_id(uint32_t id, bool supported) {
    simulated_id = id;
    uab_board_init();
    assert(!irq_disabled && uab_board_flash_jedec_id() == id);
    assert(uab_board_flash_valid() == supported);
}

int main(void) {
    assert(!uab_board_flash_valid());
    check_id(0xef4018, true);
    check_id(0x204018, true);
    check_id(0x204017, false);
    check_id(0x206018, false);
    check_id(0xc84018, false);
    check_id(0xffffff, false);
    check_id(0, false);
    puts("PASS: wireless board flash JEDEC identification");
    return 0;
}
