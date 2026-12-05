#pragma once
#include <stdbool.h>
#include <stdint.h>

// Preserve the slot phase across wrap and skip elapsed ticks after a stall.
static inline bool uab_send_slot_due(uint32_t now,uint32_t *next,uint32_t period_us){
    int32_t late=(int32_t)(now-*next);
    if(!period_us||late<0)return false;
    *next+=((uint32_t)late/period_us+1u)*period_us;
    return true;
}
