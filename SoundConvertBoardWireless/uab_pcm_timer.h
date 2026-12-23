#pragma once
#include "../firmware_common/uab_send_slot.h"

enum { UAB_PCM_PERIOD_US = 2000 };

// Measure host-independent submit spacing. Exclude the first packet of
// a new USB timeline, so a user pause is never counted as a radio stall.
typedef struct {
    uint32_t generation, last_us, max_call_us, max_gap_us, gaps_20ms;
    bool started;
} uab_wifi_tx_timing_t;

static inline void uab_wifi_tx_record(uab_wifi_tx_timing_t *t, uint32_t generation,
                                      uint32_t start, uint32_t end, bool accepted) {
    uint32_t elapsed = end - start;
    if (elapsed > t->max_call_us) t->max_call_us = elapsed;
    if (!accepted) return;
    if (t->started && t->generation == generation) {
        uint32_t gap = end - t->last_us;
        if (gap > t->max_gap_us) t->max_gap_us = gap;
        if (gap >= 20000u) t->gaps_20ms++;
    }
    t->started = true;
    t->generation = generation;
    t->last_us = end;
}

