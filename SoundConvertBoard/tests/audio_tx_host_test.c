#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "../uab_audio_packet.c"
#include "../uab_audio_tx.c"
#include "../uab_wired_pacer.h"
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
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,43,99));CHECK(uab_audio_tx_poll(&tx,5001,7,11,99,submit,NULL)==UAB_TX_EXPIRED&&calls==before);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,44,99));CHECK(uab_audio_tx_poll(&tx,1200,8,11,99,submit,NULL)==UAB_TX_STALE&&calls==before);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,44,99));CHECK(uab_audio_tx_poll(&tx,1200,7,12,99,submit,NULL)==UAB_TX_STALE);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,44,99));CHECK(uab_audio_tx_poll(&tx,1200,7,11,100,submit,NULL)==UAB_TX_STALE);
 block.captured_us=0xfffffff0u;CHECK(uab_audio_tx_prepare(&tx,&block,11,7,45,99));CHECK(uab_audio_tx_poll(&tx,32,7,11,99,submit,NULL)==UAB_TX_SENT&&sent==2);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,46,99));uab_audio_tx_clear(&tx);CHECK(!tx.length);
 CHECK(uab_audio_tx_prepare(&tx,&block,11,7,47,99));CHECK(uab_audio_tx_poll(&tx,32,7,11,99,submit,&tx)==UAB_TX_STALE&&!tx.length&&sent==2);
 uab_wired_pacer_t pace={0};uint32_t start=UINT32_MAX-5000;
 for(unsigned ms=1;ms<=12;ms++){
   uab_wired_set_interval(&pace,ms,start);uint32_t due=start+ms*1000;
   CHECK(uab_wired_batches(&pace)==(ms>1));
   CHECK(!uab_send_slot_due(due-1,&pace.next_us,pace.interval_us));
   CHECK(uab_send_slot_due(due,&pace.next_us,pace.interval_us));
   CHECK(uab_send_slot_due(due+ms*3000+77,&pace.next_us,pace.interval_us)&&pace.next_us==due+ms*4000);
 }
 uab_wired_set_interval(&pace,0,start+12000);CHECK(pace.interval_us==0&&!pace.has_boundary);
 CHECK(uab_wired_deadline(&pace,start+12001)==16000);
 CHECK(uab_wired_deadline(&pace,start+28000)==4000);
 pace.has_boundary=true;
 uab_wired_set_interval(&pace,1,start+28001);
 CHECK(!uab_wired_batches(&pace)&&!pace.has_boundary&&uab_wired_deadline(&pace,start+28002)==5000);
 block.captured_us=start;CHECK(uab_audio_tx_prepare(&tx,&block,11,7,48,99));
 writable=false;CHECK(uab_audio_tx_poll_deadline(&tx,start+12000,7,11,99,submit,NULL,16000)==UAB_TX_WAITING);
 writable=true;CHECK(uab_audio_tx_poll_deadline(&tx,start+13000,7,11,99,submit,NULL,16000)==UAB_TX_SENT);
 printf("PASS: %u production wired TX pacing/busy/retry/deadline/ownership/wrap checks\n",checks);return 0;}
