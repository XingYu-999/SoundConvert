#pragma once
#include <stdint.h>
#include <string.h>

// A playback session owns this history. Publish only successfully submitted
// datagrams, and clear the history when the USB timeline changes.
enum { UAB_REPAIR_SLOTS = 24, UAB_BUNDLE_BYTES = 1200, UAB_REPAIR_BYTES = 12 * 1024 };
typedef struct {
    uint32_t first, last;
    uint16_t bytes, offset;
} uab_cached_bundle_t;
typedef struct {
    uab_cached_bundle_t slots[UAB_REPAIR_SLOTS];
    unsigned next, count, used, write;
    uint8_t data[UAB_REPAIR_BYTES];
} uab_repair_cache_t;

static inline void uab_repair_clear(uab_repair_cache_t *cache){
    if(cache)cache->next=cache->count=cache->used=cache->write=0;
}

static inline void uab_repair_store(uab_repair_cache_t *cache,const uint8_t *packet,uint16_t bytes,
                                    uint32_t first,uint32_t last){
    if(!cache||!bytes||bytes>UAB_BUNDLE_BYTES)return;
    while(cache->count==UAB_REPAIR_SLOTS||cache->used+bytes>UAB_REPAIR_BYTES){
        unsigned oldest=(cache->next+UAB_REPAIR_SLOTS-cache->count)%UAB_REPAIR_SLOTS;
        cache->used-=cache->slots[oldest].bytes;
        cache->count--;
    }
    uab_cached_bundle_t *slot=&cache->slots[cache->next];
    slot->first=first;slot->last=last;slot->bytes=bytes;
    slot->offset=(uint16_t)cache->write;
    unsigned tail=UAB_REPAIR_BYTES-cache->write;
    if(tail>bytes)tail=bytes;
    memcpy(cache->data+cache->write,packet,tail);
    memcpy(cache->data,packet+tail,bytes-tail);
    cache->write=(cache->write+bytes)%UAB_REPAIR_BYTES;
    cache->used+=bytes;cache->count++;
    cache->next=(cache->next+1)%UAB_REPAIR_SLOTS;
}

static inline const uint8_t *uab_repair_packet(const uab_repair_cache_t *cache,
                                             const uab_cached_bundle_t *slot,uint8_t *scratch){
    unsigned tail=UAB_REPAIR_BYTES-slot->offset;
    if(tail>=slot->bytes)return cache->data+slot->offset;
    memcpy(scratch,cache->data+slot->offset,tail);
    memcpy(scratch+tail,cache->data,slot->bytes-tail);
    return scratch;
}
