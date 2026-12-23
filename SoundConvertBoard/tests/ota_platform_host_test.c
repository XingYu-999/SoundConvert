#include <assert.h>
#include <stdio.h>
#define tight_loop_contents() ((void)0)
#include "../ota/ota_platform.c"

static uint8_t part, size;
static uint32_t now, beats;
static usb_audio_state_t state;
static bool stuck;

void flash_do_cmd(const uint8_t *tx, uint8_t *rx, size_t count) {
    assert(count == 4 && tx[0] == 0x9f);
    rx[1] = 0xef; rx[2] = part; rx[3] = size;
}
void usb_audio_get_status(usb_audio_status_t *out) { out->state = state; }
void usb_audio_set_enabled(bool enabled) {
    if (!stuck) state = enabled ? USB_AUDIO_RUNNING : USB_AUDIO_STOPPED;
}
void uab_watchdog_core1_heartbeat(void) { ++beats; }
uint32_t time_us_32(void) { now += 1000; return now; }

int main(void) {
    part = 0x40; size = 0x15; wired_ota_init(); assert(uab_board_flash_valid());
    part = 0x70; wired_ota_init(); assert(uab_board_flash_valid());
    size = 0x18; wired_ota_init(); assert(!uab_board_flash_valid());
    state = USB_AUDIO_RUNNING;
    assert(usb_runtime_pause_for_flash() && state == USB_AUDIO_STOPPED);
    usb_runtime_resume_after_flash(); assert(state == USB_AUDIO_RUNNING);
    state = USB_AUDIO_STOPPED;
    assert(usb_runtime_pause_for_flash());
    usb_runtime_resume_after_flash(); assert(state == USB_AUDIO_STOPPED);
    state = USB_AUDIO_STOPPING; assert(!usb_runtime_pause_for_flash());
    state = USB_AUDIO_RUNNING; stuck = true; now = UINT32_MAX - 50000; beats = 0;
    assert(!usb_runtime_pause_for_flash() && beats >= 1200 && beats < 1300);
    puts("PASS: wired flash identity, USB pause, resume, preserved stop and busy timeout");
}
