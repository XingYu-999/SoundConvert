#include <assert.h>
#include "../net/uab_bluetooth.c"
#include "../config/uab_wifi_config.c"
static bt_handler_t handler,media_handlers[4];
static unsigned credits,sent,declined,closed,accepted_cid;
static uint32_t now;
uint32_t btstack_run_loop_get_time_ms(void){return now;}
static uint8_t transmitted[980];
static int power;
void l2cap_init(void){}void rfcomm_init(void){}void sdp_init(void){}
void l2cap_deinit(void){}void rfcomm_deinit(void){}void sdp_deinit(void){}
void gap_set_security_level(int level){assert(level==2);}
void gap_ssp_set_io_capability(int io){(void)io;}void gap_ssp_set_auto_accept(int yes){assert(yes);}
void gap_set_local_name(const char *n){assert(!strcmp(n,"SoundConvert-0123456789abcdef0123456789abcdef"));}
void gap_discoverable_control(int yes){assert(yes);}void hci_power_control(int on){power=on;}
void gap_local_bd_addr(uint8_t address[6]){for(int i=0;i<6;i++)address[i]=10+i;}
void rfcomm_accept_connection(uint16_t c){accepted_cid=c;}
void rfcomm_decline_connection(uint16_t c){declined=c;}
void rfcomm_disconnect(uint16_t c){closed=c;}
void rfcomm_register_service_with_initial_credits(bt_handler_t fn,int ch,int frame,int initial){
    assert(ch>=1&&ch<=3&&frame==(ch==2?980:512)&&initial==(ch==3?6:1));if(ch==1)handler=fn;else media_handlers[ch]=fn;
}
void spp_create_sdp_record(uint8_t *r,unsigned h,int ch,const char *n){(void)r;(void)h;(void)n;assert(ch==1);}
unsigned sdp_create_service_record_handle(void){return 1;}void sdp_register_service(uint8_t *r){(void)r;}
void rfcomm_grant_credits(uint16_t c,int n){assert((c==7||c==10||c==11)&&n==1);credits++;}
int rfcomm_request_can_send_now_event(uint16_t c){assert(c==7||c==10||c==11);return 0;}
int rfcomm_send(uint16_t c,uint8_t *bytes,uint16_t size){assert((c==7||c==10||c==11)&&size<=980);memcpy(transmitted,bytes,size);sent+=size;return 0;}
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
    char address[16];assert(uab_bt_address(address)&&!strcmp(address,"BT-0A0B0C0D0E0F"));
    for(unsigned ch=2;ch<=3;ch++){
        uint8_t c=8+ch;
        uint8_t ev[]={RFCOMM_EVENT_INCOMING_CONNECTION,c,0,240};
        bt_handler_t audio=media_handlers[ch];assert(audio);
        audio(HCI_EVENT_PACKET,0,ev,4);ev[0]=RFCOMM_EVENT_CHANNEL_OPENED;audio(HCI_EVENT_PACKET,0,ev,4);
        uint32_t key=uab_bt_media_id(ch);assert(key);
        uab_bt_media_bind(ch,true);
        uint8_t probe[96]={0};memcpy(probe,ch==2?"UABA":"UABM",4);probe[4]=1;probe[5]=48;probe[7]=8;
        memcpy(probe+48,probe,48);
        audio(RFCOMM_DATA_PACKET,c,probe,17);assert(!uab_bt_media_read(ch,key,received,sizeof received));
        audio(RFCOMM_DATA_PACKET,c,probe+17,79);
        for(int i=0;i<2;i++)assert(uab_bt_media_read(ch,key,received,sizeof received)==48&&!memcmp(received,probe,48));
        assert(uab_bt_media_send(ch,key,probe,48)&&!uab_bt_media_send(ch,key,received,200));
        ev[0]=RFCOMM_EVENT_CAN_SEND_NOW;audio(HCI_EVENT_PACKET,0,ev,4);assert(!memcmp(transmitted,probe,48));
        if(ch==3){
            uint8_t voice[224]={0};
            memcpy(voice,probe,48);voice[7]=0;voice[30]=187;voice[31]=128;voice[33]=48;
            voice[34]=voice[35]=1;voice[37]=176;voice[38]=1;voice[39]=16;
            for(unsigned i=0;i<16;i++){voice[48+i*11]=i;voice[51+i*11]=7;}
            audio(RFCOMM_DATA_PACKET,c,voice,144);
            assert(!uab_bt_media_read(ch,key,received,sizeof received));
            audio(RFCOMM_DATA_PACKET,c,voice+144,80);
            for(unsigned i=0;i<16;i++){
                assert(uab_bt_media_read(ch,key,received,sizeof received)==144);
                assert(received[19]==i&&read_be(received+20,8)==i*48&&received[48]==i&&received[58]==i+11);
            }
            assert(!uab_bt_media_read(ch,key,received,sizeof received));
        }
        if(ch==2){
            uint8_t frame[80]={0};memcpy(frame,"UABA",4);frame[4]=2;frame[5]=48;frame[33]=128;frame[37]=32;frame[38]=2;
            for(unsigned i=0;i<4;i++){
                frame[19]=i;frame[26]=i>>1;frame[27]=i*128;frame[48]=i;
                assert(uab_bt_media_send(ch,key,frame,sizeof frame));
            }
            assert(playback.requested&&playback.pending==176);
            audio(HCI_EVENT_PACKET,0,ev,4);
            assert(transmitted[39]==3&&transmitted[144]==3);
            assert(uab_bt_media_send(ch,key,frame,sizeof frame)&&!playback.requested);
            now+=9;uab_bt_media_poll();assert(playback.requested);
            audio(HCI_EVENT_PACKET,0,ev,4);
        }
        ev[0]=RFCOMM_EVENT_CHANNEL_CLOSED;audio(HCI_EVENT_PACKET,0,ev,4);
        assert(!uab_bt_media_id(ch)&&!uab_bt_media_send(ch,key,probe,48));
        ev[0]=RFCOMM_EVENT_INCOMING_CONNECTION;audio(HCI_EVENT_PACKET,0,ev,4);
        ev[0]=RFCOMM_EVENT_CHANNEL_OPENED;audio(HCI_EVENT_PACKET,0,ev,4);
        assert(uab_bt_media_id(ch)!=key&&!uab_bt_media_send(ch,key,probe,48));
        uab_bt_media_bind(ch,true);
        probe[36]=0xff;audio(RFCOMM_DATA_PACKET,c,probe,48);
        assert(!uab_bt_media_read(ch,uab_bt_media_id(ch),received,sizeof received)&&!uab_bt_media_id(ch));
    }
    uab_bt_stop();assert(uab_bt_state()==UAB_NET_CLOSED);
    puts("PASS: production RFCOMM credits, MTU, fragmented reads, backpressure and reconnect");return 0;
}
