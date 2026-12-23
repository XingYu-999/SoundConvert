#include <assert.h>
#include <stdio.h>
#include "../uab_wired_repair.h"

int main(void){
    static uab_wired_repair_t cache;
    uint8_t audio[48+USB_AUDIO_MAX_PCM_BYTES]={0};
    uint64_t now=UINT64_C(4294967290);
    for(unsigned i=0;i<12;i++){
        audio[48]=(uint8_t)i;
        uab_wired_remember(&cache,UINT32_MAX-5+i,audio,sizeof(audio),now+i);
    }
    assert(!uab_wired_request(&cache,1,0,now+12));
    assert(!uab_wired_request(&cache,1,13,now+12));
    assert(uab_wired_request(&cache,UINT32_MAX-5,12,now+12));
    assert(!uab_wired_request(&cache,0,1,now+100));
    for(unsigned i=0;i<12;i++){
        const uab_wired_saved_packet_t *slot=uab_wired_next(&cache,now+100+i*200);
        assert(slot&&slot->length==sizeof(audio)&&slot->bytes[48]==i);
        assert(uab_wired_next(&cache,now+200+i*200)==slot);
        uab_wired_repaired(&cache);
    }
    assert(!uab_wired_next(&cache,now+4000));
    assert(uab_wired_request(&cache,1,2,now+8100));
    assert(!uab_wired_next(&cache,now+14101));
    uab_wired_remember(&cache,33,audio,48,now+15000);
    assert(uab_wired_request(&cache,1,2,now+17000));
    assert(uab_wired_next(&cache,now+17000)->sequence==2);
    assert(uab_wired_request(&cache,2,2,now+33000));
    assert(!uab_wired_next(&cache,now+33000));
    uab_wired_repair_clear(&cache);
    assert(uab_wired_request(&cache,33,1,now+34000));
    assert(!uab_wired_next(&cache,now+34000));
    puts("PASS: wired repair copy, sequence/timer wrap, retry, limits, expiry, overwritten slot and generation isolation");
    return 0;
}
