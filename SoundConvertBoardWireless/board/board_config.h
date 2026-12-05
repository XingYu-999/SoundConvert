#ifndef UAB_BOARD_CONFIG_H
#define UAB_BOARD_CONFIG_H
#define UAB_BOARD_MODEL "RP2350B-Plus-W"
#define UAB_BOARD_ID 0x57503242u
#define UAB_FLASH_BYTES (16u * 1024u * 1024u)
#define UAB_CONFIG_OFFSET (UAB_FLASH_BYTES - 8192u)
#define UAB_LED_GPIO 23u
/* External recovery jumper: GPIO2 to GND. No QSPI manipulation at runtime. */
#define UAB_MAINTENANCE_GPIO 2u
#ifndef __ASSEMBLER__
#include <stdbool.h>
#include <stdint.h>
void uab_board_init(void); /* Core0, before Core1 and before config reads */
uint32_t uab_board_flash_jedec_id(void);
bool uab_board_flash_valid(void);
#endif
#endif
