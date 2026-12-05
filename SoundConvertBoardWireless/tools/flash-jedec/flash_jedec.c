#include <stdio.h>
#include "hardware/flash.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "pico/stdlib.h"

int main(void) {
    const uint8_t command[4] = {0x9f, 0, 0, 0};
    uint8_t replies[3][4];
    for (size_t i = 0; i < 3; ++i) {
        uint32_t interrupts = save_and_disable_interrupts();
        flash_do_cmd(command, replies[i], sizeof(command));
        restore_interrupts(interrupts);
    }
    stdio_init_all();
    while (true) {
        for (size_t i = 0; i < 3; ++i) {
            printf("JEDEC[%u] = %02X %02X %02X\n", (unsigned)i + 1,
                   replies[i][1], replies[i][2], replies[i][3]);
        }
        // 'q' returns to the installed application. A power cycle does the same.
        if (getchar_timeout_us(1000000) == 'q') {
            watchdog_reboot(0, 0, 0);
            while (true) tight_loop_contents();
        }
    }
}
