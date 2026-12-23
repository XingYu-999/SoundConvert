#include "ota_platform.h"
#include "hardware/flash.h"
#include "hardware/sync.h"
#include "pico/stdlib.h"
#include "usb_audio.h"
#include "uab_watchdog.h"

static bool flash_valid, resume_audio;

void wired_ota_init(void) {
    // Check the physical W25Q16JV before launching the other core.
    const uint8_t command[] = {0x9f, 0, 0, 0};
    uint8_t reply[sizeof(command)];
    uint32_t irq = save_and_disable_interrupts();
    flash_do_cmd(command, reply, sizeof(command));
    restore_interrupts(irq);
    // W25Q16JV IQ/JQ and IM/JM variants (JEDEC 9Fh).
    flash_valid = reply[1] == 0xef && (reply[2] == 0x40 || reply[2] == 0x70) && reply[3] == 0x15;
}

bool uab_board_flash_valid(void) { return flash_valid; }

bool usb_runtime_pause_for_flash(void) {
    usb_audio_status_t usb;
    usb_audio_get_status(&usb);
    if (usb.state != USB_AUDIO_RUNNING && usb.state != USB_AUDIO_STOPPED) return false;
    resume_audio = usb.state == USB_AUDIO_RUNNING;
    usb_audio_set_enabled(false);
    uint32_t start = time_us_32();
    do {
        uab_watchdog_core1_heartbeat();
        usb_audio_get_status(&usb);
        if (usb.state == USB_AUDIO_STOPPED) return true;
        if (usb.state == USB_AUDIO_FAULT) break;
        tight_loop_contents();
    } while ((uint32_t)(time_us_32() - start) < 1200000);
    usb_runtime_resume_after_flash();
    return false;
}

void usb_runtime_resume_after_flash(void) {
    if (resume_audio) usb_audio_set_enabled(true);
    resume_audio = false;
}
