#include "usb_cdc_config.h"
#include "tusb.h"
#include <stdatomic.h>
#include <string.h>
/* Each ring has exactly one producer and one consumer. Payload precedes release. */
typedef struct { uint8_t data[8192]; atomic_uint head,tail; } ring_t;
static ring_t rx,tx;
static atomic_bool connected,hardware_idle=true;
static unsigned read_ring(ring_t *r,uint8_t *out,unsigned cap) {
    unsigned t=atomic_load_explicit(&r->tail,memory_order_relaxed),h=atomic_load_explicit(&r->head,memory_order_acquire),n=h-t;
    if(n>cap)n=cap;for(unsigned i=0;i<n;i++)out[i]=r->data[(t+i)&8191];
    atomic_store_explicit(&r->tail,t+n,memory_order_release);return n;
}
static bool write_ring(ring_t *r,const uint8_t *data,unsigned n) {
    unsigned h=atomic_load_explicit(&r->head,memory_order_relaxed),t=atomic_load_explicit(&r->tail,memory_order_acquire);
    if(n>8192-(h-t))return false;for(unsigned i=0;i<n;i++)r->data[(h+i)&8191]=data[i];
    atomic_store_explicit(&r->head,h+n,memory_order_release);return true;
}
unsigned usb_cdc_config_read(uint8_t *out,unsigned cap){return read_ring(&rx,out,cap);}
bool usb_cdc_config_write(const uint8_t *p,unsigned n){atomic_store(&hardware_idle,false);return write_ring(&tx,p,n);}
bool usb_cdc_config_tx_idle(void){return atomic_load_explicit(&tx.head,memory_order_acquire)==atomic_load_explicit(&tx.tail,memory_order_acquire)&&atomic_load(&hardware_idle);}
bool usb_cdc_config_connected(void){return atomic_load_explicit(&connected,memory_order_acquire);}
void usb_cdc_config_task(void) {
    bool live=tud_cdc_connected();atomic_store_explicit(&connected,live,memory_order_release);
    uint8_t bytes[64];unsigned used=atomic_load(&rx.head)-atomic_load_explicit(&rx.tail,memory_order_acquire);
    if(live && used<=8192-64 && tud_cdc_available()){unsigned n=tud_cdc_read(bytes,sizeof(bytes));write_ring(&rx,bytes,n);}
    if(live){unsigned available=tud_cdc_write_available();if(available>64)available=64;unsigned n=read_ring(&tx,bytes,available);if(n)tud_cdc_write(bytes,n);tud_cdc_write_flush();}
    atomic_store(&hardware_idle,tud_cdc_write_available()==CFG_TUD_CDC_TX_BUFSIZE);
}
