#pragma once
#include "../firmware_common/uab_send_slot.h"
#include "usb/usb_timing.h"

typedef struct {
    uint32_t next_us, boundary, interval_us, previous_us, transition_at;
    bool has_boundary;
} uab_wired_pacer_t;

static inline uint32_t uab_wired_deadline(const uab_wired_pacer_t *p,uint32_t now){
    uint32_t hold=p->interval_us;
    if(p->previous_us>hold && (uint32_t)(now-p->transition_at)<p->previous_us+UAB_AUDIO_BLOCK_DEADLINE_US)
        hold=p->previous_us;
    return UAB_AUDIO_BLOCK_DEADLINE_US+hold;
}
static inline void uab_wired_set_interval(uab_wired_pacer_t *p,unsigned ms,uint32_t now){
    p->previous_us=uab_wired_deadline(p,now)-UAB_AUDIO_BLOCK_DEADLINE_US;
    p->transition_at=now;
    p->interval_us=ms*1000u;
    p->next_us=now+p->interval_us;
    if(!p->interval_us)p->has_boundary=false;
}
