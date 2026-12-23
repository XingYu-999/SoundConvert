#pragma once
#include <stdbool.h>
#include <stdint.h>
#include <string.h>

// The caller verifies the negotiated UDP endpoint and stream identity.
// Both UABA and UABM reserve bytes 16..39 for audio data, absent on PROBE.
static inline bool uab_probe_valid(const uint8_t *packet, size_t length, const char magic[4]) {
    static const uint8_t empty[24] = {0};
    return length == 48 && !memcmp(packet, magic, 4) &&
           packet[4] == 1 && packet[5] == 48 && packet[6] == 0 && packet[7] == 8 &&
           !memcmp(packet + 16, empty, sizeof(empty));
}

// STOP is idempotent after teardown. A late STOP for the previous stream
// cannot tear down its replacement, including while waiting for PROBE.
static inline bool uab_stream_can_stop(bool prepared, uint32_t current, uint64_t requested) {
    return !prepared || (current != 0 && requested == current);
}
