#ifndef UAB_USB_CDC_CONFIG_H
#define UAB_USB_CDC_CONFIG_H
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
void usb_cdc_config_task(void); /* Core0; TinyUSB owner */
unsigned usb_cdc_config_read(uint8_t *out,unsigned capacity); /* Core1 */
bool usb_cdc_config_write(const uint8_t *data,unsigned size); /* Core1, all or nothing */
bool usb_cdc_config_tx_idle(void);
bool usb_cdc_config_connected(void);
#endif
