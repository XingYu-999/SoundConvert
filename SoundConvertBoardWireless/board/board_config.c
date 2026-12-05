#include "board_config.h"
#include "hardware/flash.h"
#include "hardware/sync.h"
static uint32_t flash_jedec_id;

void uab_board_init(void) {
    const uint8_t command[] = {0x9f, 0, 0, 0};
    uint8_t reply[sizeof(command)];
    uint32_t irq = save_and_disable_interrupts();
    flash_do_cmd(command, reply, sizeof(command));
    restore_interrupts(irq);
    flash_jedec_id = ((uint32_t)reply[1] << 16) | ((uint32_t)reply[2] << 8) | reply[3];
}

uint32_t uab_board_flash_jedec_id(void) {
    return flash_jedec_id;
}

bool uab_board_flash_valid(void) {
    // Both 16 MiB parts support 4 KiB sector erase and 256-byte page program.
    return flash_jedec_id == 0xef4018u  /* Winbond W25Q128JV */
        || flash_jedec_id == 0x204018u; /* XMC XM25QH128C */
}
