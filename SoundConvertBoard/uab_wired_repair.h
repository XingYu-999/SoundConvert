#pragma once
#include <stdbool.h>
#include <stdint.h>
#include <string.h>
#include "usb/usb_audio.h"

// Core 1 owns the history, request cursor and UDP socket. Never wait for
// retransmission, and never feed a retransmission back into this history.
enum { UAB_WIRED_HISTORY=32, UAB_WIRED_MAX_REPAIR=12 };
typedef struct {
    uint32_t sequence;
    uint64_t submitted_us;
    uint16_t length;
    uint8_t bytes[48+USB_AUDIO_MAX_PCM_BYTES];
} uab_wired_saved_packet_t;
typedef struct {
    uab_wired_saved_packet_t packets[UAB_WIRED_HISTORY];
    uint32_t valid, next;
    uint64_t requested_us;
    unsigned remaining;
} uab_wired_repair_t;

static inline void uab_wired_repair_clear(uab_wired_repair_t *r){
    r->valid=0;
    r->remaining=0;
    r->requested_us=0;
}
static inline void uab_wired_remember(uab_wired_repair_t *r,uint32_t sequence,
                                      const uint8_t *packet,uint16_t bytes,uint64_t now){
    unsigned i=sequence%UAB_WIRED_HISTORY;
    uab_wired_saved_packet_t *slot=&r->packets[i];
    if(bytes<48||bytes>sizeof(slot->bytes))return;
    memcpy(slot->bytes,packet,bytes);
    slot->length=bytes;
    slot->sequence=sequence;
    slot->submitted_us=now;
    r->valid|=UINT32_C(1)<<i;
}
static inline bool uab_wired_request(uab_wired_repair_t *r,uint32_t first,unsigned count,uint64_t now){
    if(!count||count>UAB_WIRED_MAX_REPAIR||(r->requested_us&&now-r->requested_us<8000))return false;
    r->next=first;
    r->remaining=count;
    r->requested_us=now;
    return true;
}
static inline const uab_wired_saved_packet_t *uab_wired_next(uab_wired_repair_t *r,uint64_t now){
    if(now-r->requested_us>6000)r->remaining=0;
    while(r->remaining){
        unsigned i=r->next%UAB_WIRED_HISTORY;
        const uab_wired_saved_packet_t *slot=&r->packets[i];
        if((r->valid&(UINT32_C(1)<<i)) && slot->sequence==r->next &&
           now-slot->submitted_us<=32000)return slot;
        r->next++;
        r->remaining--;
    }
    return NULL;
}
static inline void uab_wired_repaired(uab_wired_repair_t *r){
    if(r->remaining){r->next++;r->remaining--;}
}
