#include <assert.h>
#include "../net/uab_bluetooth.c"
#include "../config/uab_wifi_config.c"
static bt_handler_t handler;
static unsigned credits,sent,declined,closed,accepted_cid;
static uint8_t transmitted[64];
static int power;
void l2cap_init(void){}void rfcomm_init(void){}void sdp_init(void){}
void l2cap_deinit(void){}void rfcomm_deinit(void){}void sdp_deinit(void){}
void gap_set_security_level(int level){assert(level==2);}
void gap_ssp_set_io_capability(int io){(void)io;}void gap_ssp_set_auto_accept(int yes){assert(yes);}
void gap_set_local_name(const char *n){assert(!strcmp(n,"SoundConvert-0123456789abcdef0123456789abcdef"));}
void gap_discoverable_control(int yes){assert(yes);}void hci_power_control(int on){power=on;}
void rfcomm_accept_connection(uint16_t c){accepted_cid=c;}
void rfcomm_decline_connection(uint16_t c){declined=c;}
void rfcomm_disconnect(uint16_t c){closed=c;}
void rfcomm_register_service_with_initial_credits(bt_handler_t fn,int ch,int frame,int initial){
    assert(ch==1&&frame==512&&initial==1);handler=fn;
}
void spp_create_sdp_record(uint8_t *r,unsigned h,int ch,const char *n){(void)r;(void)h;(void)n;assert(ch==1);}
unsigned sdp_create_service_record_handle(void){return 1;}void sdp_register_service(uint8_t *r){(void)r;}
void rfcomm_grant_credits(uint16_t c,int n){assert(c==7&&n==1);credits++;}
int rfcomm_request_can_send_now_event(uint16_t c){assert(c==7);return 0;}
int rfcomm_send(uint16_t c,uint8_t *bytes,uint16_t size){assert(c==7&&size<=64);memcpy(transmitted,bytes,size);sent+=size;return 0;}
static void event(uint8_t type,uint8_t channel_id){
    uint8_t p[]={type,channel_id,0,64};handler(HCI_EVENT_PACKET,0,p,sizeof(p));
}
int main(void){
    uab_bt_set_identity("0123456789abcdef0123456789abcdef");uab_bt_start();
    event(RFCOMM_EVENT_INCOMING_CONNECTION,7);assert(accepted_cid==7);
    event(RFCOMM_EVENT_CHANNEL_OPENED,7);assert(uab_bt_state()==UAB_NET_TCP&&uab_bt_accept()&&!uab_bt_accept());
    event(RFCOMM_EVENT_INCOMING_CONNECTION,8);assert(declined==8);
    uint8_t payload[512],received[512];for(unsigned i=0;i<512;i++)payload[i]=(uint8_t)i;
    handler(RFCOMM_DATA_PACKET,7,payload,512);assert(uab_bt_read(received,32)==32&&credits==0);
    assert(uab_bt_available()==480&&uab_bt_read(received+32,480)==480&&credits==1&&!memcmp(payload,received,512));
    assert(uab_bt_write(payload,512)==64&&uab_bt_write(payload,64)==0);
    event(RFCOMM_EVENT_CAN_SEND_NOW,7);assert(sent==64&&!memcmp(transmitted,payload,64));
    handler(RFCOMM_DATA_PACKET,7,payload,48);handler(RFCOMM_DATA_PACKET,7,payload,48);
    assert(closed==7&&uab_bt_state()==UAB_NET_CLOSED);
    event(RFCOMM_EVENT_CHANNEL_CLOSED,7);assert(!uab_bt_available());
    event(RFCOMM_EVENT_INCOMING_CONNECTION,7);event(RFCOMM_EVENT_CHANNEL_OPENED,7);
    assert(uab_bt_accept()&&uab_bt_available()==0);
    uab_bt_set_suspended(true);assert(power==HCI_POWER_OFF&&uab_bt_state()==UAB_NET_CLOSED);
    event(RFCOMM_EVENT_INCOMING_CONNECTION,9);assert(declined==9);
    uab_bt_set_suspended(false);assert(power==HCI_POWER_ON);
    event(RFCOMM_EVENT_INCOMING_CONNECTION,7);event(RFCOMM_EVENT_CHANNEL_OPENED,7);assert(uab_bt_accept());
    uab_bt_stop();assert(uab_bt_state()==UAB_NET_CLOSED);
    puts("PASS: production RFCOMM credits, MTU, fragmented reads, backpressure and reconnect");return 0;
}
