#pragma once
// RP2350 signed A/B update protocol shared by Ethernet and Wi-Fi boards.
#include <stdbool.h>
#include <stdint.h>

bool ota_trial_pending(void);
void ota_prepare_trial(bool usb_ok);
void ota_confirm_trial(bool network_ok);
bool ota_waiting_for_trial(void);
int ota_inspect_slot(const char **reason);
bool ota_busy(void);
bool ota_reboot_pending(void);
void ota_poll(uint64_t now_ms);
void ota_disconnect(unsigned socket);
const char *ota_begin(unsigned socket, const char *header_hex, uint64_t now_ms);
const char *ota_begin_signed(unsigned socket, const char *header_hex, uint64_t now_ms, bool restore_older);
const char *ota_write(unsigned socket, int offset, const char *data_hex, uint64_t now_ms);
const char *ota_finish(unsigned socket, uint64_t now_ms);
