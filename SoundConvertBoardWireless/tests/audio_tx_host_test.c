#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "../uab_audio_packet.c"
#include "../uab_audio_tx.c"
#include "../uab_pcm_timer.h"
#include "../uab_audio_repair.h"
static unsigned checks,calls,sent;static bool writable;static uint8_t sent_packet[624];
#define CHECK(x) do{checks++;assert(x);}while(0)
static bool submit(const uint8_t*p,uint16_t n,void*c){calls++;if(c){uab_audio_tx_clear(c);return false;}if(!writable)return false;memcpy(sent_packet,p,n);sent++;return true;}
int main(void){uab_audio_tx_t tx={0};usb_audio_block_t block={0};block.sample_rate=96000;block.sample_format=2;block.frames=96;block.generation=7;block.captured_us=1000;block.pcm[0]=0x95;
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,42,99));CHECK(tx.length==624);
 CHECK(uab_audio_tx_poll(&tx,1100,7,11,99,submit,NULL)==UAB_TX_WAITING&&tx.length==624&&sent==0);
 CHECK(!uab_audio_tx_prepare(&tx,&block,12,7,43,100));block.pcm[0]=0;
 CHECK(uab_audio_tx_poll(&tx,4000,7,11,99,submit,NULL)==UAB_TX_WAITING&&sent==0);
 writable=true;CHECK(uab_audio_tx_poll(&tx,4999,7,11,99,submit,NULL)==UAB_TX_SENT&&sent==1&&!tx.length);
 CHECK(sent_packet[48]==0x95&&sent_packet[19]==42);unsigned before=calls;
 CHECK(uab_audio_tx_poll(&tx,5000,7,11,99,submit,NULL)==UAB_TX_IDLE&&calls==before&&sent==1);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,43,99));CHECK(uab_audio_tx_poll(&tx,block.captured_us+UAB_AUDIO_BLOCK_DEADLINE_US+1,7,11,99,submit,NULL)==UAB_TX_EXPIRED&&calls==before);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,44,99));CHECK(uab_audio_tx_poll(&tx,1200,8,11,99,submit,NULL)==UAB_TX_STALE&&calls==before);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,44,99));CHECK(uab_audio_tx_poll(&tx,1200,7,12,99,submit,NULL)==UAB_TX_STALE);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,44,99));CHECK(uab_audio_tx_poll(&tx,1200,7,11,100,submit,NULL)==UAB_TX_STALE);
 block.captured_us=0xfffffff0u;CHECK(uab_audio_tx_prepare(&tx,&block,11,7,45,99));CHECK(uab_audio_tx_poll(&tx,32,7,11,99,submit,NULL)==UAB_TX_SENT&&sent==2);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,46,99));uab_audio_tx_clear(&tx);CHECK(!tx.length);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,47,99));CHECK(uab_audio_tx_poll(&tx,32,7,11,99,submit,&tx)==UAB_TX_STALE&&!tx.length&&sent==2);
 uint32_t next=UINT32_MAX-999;
 uab_wifi_tx_timing_t timing={0};
 uab_wifi_tx_record(&timing,7,UINT32_MAX-1100,UINT32_MAX-999,true);
 uab_wifi_tx_record(&timing,7,1800,2000,true);
 CHECK(timing.max_call_us==200&&timing.max_gap_us==3000&&!timing.gaps_20ms);
 uab_wifi_tx_record(&timing,7,3000,21500,false);
 uab_wifi_tx_record(&timing,7,21900,22000,true);
 CHECK(timing.max_call_us==18500&&timing.max_gap_us==20000&&timing.gaps_20ms==1);
 uab_wifi_tx_record(&timing,8,900000,900050,true);
 CHECK(timing.max_gap_us==20000&&timing.gaps_20ms==1);
 CHECK(!uab_send_slot_due(next-1,&next,UAB_PCM_PERIOD_US));
 CHECK(uab_send_slot_due(UINT32_MAX-999,&next,UAB_PCM_PERIOD_US)&&next==1000);
 CHECK(!uab_send_slot_due(999,&next,UAB_PCM_PERIOD_US));
 CHECK(uab_send_slot_due(7150,&next,UAB_PCM_PERIOD_US)&&next==9000);
 CHECK(!uab_send_slot_due(7150,&next,UAB_PCM_PERIOD_US));
 for(uint32_t ms=1;ms<=12;ms++){next=100;CHECK(uab_send_slot_due(100,&next,ms*1000)&&next==100+ms*1000);CHECK(!uab_send_slot_due(next-1,&next,ms*1000));}
 static uab_repair_cache_t history;
 uint8_t source[UAB_BUNDLE_BYTES],scratch[UAB_BUNDLE_BYTES];
 for(unsigned i=0;i<80;i++){
   unsigned size=i%3==0?246:i%3==1?486:966;
   memset(source,(int)i,size);uab_repair_store(&history,source,size,i,i);
   CHECK(history.count<=UAB_REPAIR_SLOTS&&history.used<=UAB_REPAIR_BYTES);
   unsigned total=0,oldest=(history.next+UAB_REPAIR_SLOTS-history.count)%UAB_REPAIR_SLOTS;
   for(unsigned j=0;j<history.count;j++){
     const uab_cached_bundle_t *slot=&history.slots[(oldest+j)%UAB_REPAIR_SLOTS];
     const uint8_t *data=uab_repair_packet(&history,slot,scratch);
     CHECK(slot->first==i+1-history.count+j&&slot->first==slot->last);
     for(unsigned k=0;k<slot->bytes;k++)assert(data[k]==(uint8_t)slot->first);
     total+=slot->bytes;
   }
   CHECK(total==history.used);
 }
 uab_repair_clear(&history);CHECK(!history.used&&!history.count&&!history.write);
 printf("PASS: %u production audio TX and PCM slot checks\n",checks);return 0;}
