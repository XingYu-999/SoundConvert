#ifndef UAB_USB_RUNTIME_H
#define UAB_USB_RUNTIME_H
#include <stdbool.h>
void usb_runtime_select(bool maintenance); /* before Core1 launch */
bool usb_runtime_maintenance(void);
void usb_runtime_task(void); /* Core0 */
bool usb_runtime_flash_paused(void);
bool usb_runtime_pause_for_flash(void); /* Core1, bounded handshake */
void usb_runtime_resume_after_flash(void);
void usb_runtime_request_maintenance(void); /* once-only watchdog scratch */
bool usb_runtime_consume_maintenance_request(void);
bool usb_runtime_suspended(void);
#endif
