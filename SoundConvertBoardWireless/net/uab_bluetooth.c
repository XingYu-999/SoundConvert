#include "uab_bluetooth.h"
#include "btstack.h"
#include "../uab_ima_adpcm.h"
#include <stdio.h>
#include <string.h>

enum { channel = 1, mtu = 512, audio_mtu = 980, capture_credits = 6 };
static uint8_t service[160], input[mtu], output[mtu];
static char name[64];
static uint16_t cid, negotiated_mtu, input_at, input_length, output_length;
static bool opened, accepted, suspended;

// All access, including CAN_SEND_NOW, is on the BTstack/lwIP owner core.
// Keep a partial frame plus a full receive window. Channel 2 only
// receives the probe. Channel 3 needs several credits in flight.
typedef struct {
    uint16_t cid, frame_size, used, pending;
    uint32_t connection, began_ms;
    uint8_t grant, part;
    bool requested,bound;
    uint8_t tx[audio_mtu];
} media_t;
static media_t playback, microphone;
static uint8_t playback_rx[audio_mtu+48], microphone_rx[capture_credits*mtu+224];
static uint8_t *rx_buffer(media_t *m){return m==&playback?playback_rx:microphone_rx;}
static void grant_consumed(media_t *m){
    if(m->grant && m->connection && m->used<(m==&playback?48:224)){
        uint8_t count=m->grant;m->grant=0;
        rfcomm_grant_credits(m->cid,count);
    }
}
static uint32_t connection_number;
static media_t *media(unsigned ch){return ch==UAB_BT_PLAYBACK?&playback:&microphone;}
static void drop_media(media_t *m){
    uint16_t old=m->cid;
    memset(m,0,sizeof(*m));
    if(old)rfcomm_disconnect(old);
}
static void media_event(media_t *m,uint8_t type,uint16_t source,uint8_t *packet,uint16_t size){
    if(type==RFCOMM_DATA_PACKET){
        if(source!=m->cid||!m->connection)return;
        if(!m->bound){rfcomm_grant_credits(m->cid,1);return;}
        if(size>m->frame_size||m->used+size>(m==&playback?sizeof playback_rx:sizeof microphone_rx)){drop_media(m);return;}
        memcpy(rx_buffer(m)+m->used,packet,size);
        m->used+=size;m->grant++;if(!size)grant_consumed(m);
        return;
    }
    if(type!=HCI_EVENT_PACKET)return;
    uint16_t incoming;
    switch(hci_event_packet_get_type(packet)){
    case RFCOMM_EVENT_INCOMING_CONNECTION:
        incoming=rfcomm_event_incoming_connection_get_rfcomm_cid(packet);
        if(suspended||m->cid)rfcomm_decline_connection(incoming);
        else {m->cid=incoming;rfcomm_accept_connection(incoming);}
        break;
    case RFCOMM_EVENT_CHANNEL_OPENED:
        if(rfcomm_event_channel_opened_get_rfcomm_cid(packet)!=m->cid)break;
        if(rfcomm_event_channel_opened_get_status(packet)){memset(m,0,sizeof(*m));break;}
        m->frame_size=rfcomm_event_channel_opened_get_max_frame_size(packet);
        if(m->frame_size<192){drop_media(m);break;}
        if(++connection_number==0)++connection_number;
        m->connection=connection_number;
        break;
    case RFCOMM_EVENT_CAN_SEND_NOW:
        if(rfcomm_event_can_send_now_get_rfcomm_cid(packet)==m->cid && m->pending){
            uint16_t n=m->pending;m->pending=0;m->requested=false;
            if(rfcomm_send(m->cid,m->tx,n))drop_media(m);
        }
        break;
    case RFCOMM_EVENT_CHANNEL_CLOSED:
        if(rfcomm_event_channel_closed_get_rfcomm_cid(packet)==m->cid)memset(m,0,sizeof(*m));
        break;
    }
}
static void playback_handler(uint8_t type,uint16_t src,uint8_t *p,uint16_t n){media_event(&playback,type,src,p,n);}
static void microphone_handler(uint8_t type,uint16_t src,uint8_t *p,uint16_t n){media_event(&microphone,type,src,p,n);}
bool uab_bt_address(char out[16]){
    uint8_t a[6];gap_local_bd_addr(a);
    if(!(a[0]|a[1]|a[2]|a[3]|a[4]|a[5]))return false;
    snprintf(out,16,"BT-%02X%02X%02X%02X%02X%02X",a[0],a[1],a[2],a[3],a[4],a[5]);
    return true;
}
bool uab_bt_media_active(void){return playback.bound||microphone.bound;}
uint32_t uab_bt_media_id(unsigned ch){return media(ch)->connection;}
void uab_bt_media_bind(unsigned ch,bool bound){
    media_t *m=media(ch);
    m->bound=bound;
    m->used=m->pending=m->part=0;m->requested=false;
    grant_consumed(m);
}
static void request_send(media_t *m){
    if(!m->pending||m->requested)return;
    // A request may deliver CAN_SEND_NOW synchronously.
    m->requested=true;
    if(rfcomm_request_can_send_now_event(m->cid))drop_media(m);
}
void uab_bt_media_poll(void){
    if(playback.pending&&!playback.requested&&btstack_run_loop_get_time_ms()-playback.began_ms>=9)
        request_send(&playback);
}
static uint64_t read_be(const uint8_t *p,unsigned n){
    uint64_t v=0;while(n--)v=(v<<8)|*p++;return v;
}
// RFCOMM only: byte 39 counts extra consecutive SBC frames sharing this
// header. Never infer a missing sequence number, sample, or USB generation.
static bool append_sbc(media_t *m,const uint8_t *data,unsigned size){
    const uint8_t *first=m->tx;
    unsigned count=first[39]+1u;
    if(count>=12||memcmp(first,data,16)||memcmp(first+28,data+28,11)||memcmp(first+40,data+40,8)||
       (uint32_t)(read_be(first+16,4)+count)!=read_be(data+16,4)||
       read_be(first+20,8)+128u*count!=read_be(data+20,8))return false;
    memcpy(m->tx+m->pending,data+48,size-48);
    m->pending+=size-48;m->tx[39]++;
    return true;
}
bool uab_bt_media_send(unsigned ch,uint32_t connection,const uint8_t *data,unsigned size){
    media_t *m=media(ch);
    unsigned limit=m->frame_size<audio_mtu?m->frame_size:audio_mtu;
    if(!connection||m->connection!=connection||size<48||size>limit)return false;
    bool sbc=m==&playback&&size>48&&data[4]==2&&data[38]==2;
    if(m->pending){
        if(!sbc||m->pending+size-48>limit||!append_sbc(m,data,size)){
            request_send(m);
            return false;
        }
    }else{
        memcpy(m->tx,data,size);m->pending=size;m->began_ms=btstack_run_loop_get_time_ms();
    }
    if(!sbc||m->tx[39]>=3||m->pending+size-48>limit)request_send(m);
    return m->connection==connection;
}
// A 16 ms microphone batch contains sixteen independent 16 kHz mono
// IMA blocks. Expand one millisecond per poll to keep USB and control
// responsive. Each block starts with an S16LE predictor and a step index.
static void put_be(uint8_t *p,uint64_t value,unsigned n){
    while(n){p[--n]=(uint8_t)value;value>>=8;}
}
static bool expand_voice(const uint8_t *rx,unsigned part,uint8_t *data){
    const uint8_t *src=rx+48+part*11;
    unsigned step_index=src[2];
    if(step_index>88||read_be(rx+20,8)>UINT64_MAX-768)return false;
    memcpy(data,rx,48);
    put_be(data+16,read_be(rx+16,4)+part,4);
    put_be(data+20,read_be(rx+20,8)+part*48,8);
    data[37]=96;data[38]=data[39]=0;
    int sample=(int16_t)((unsigned)src[0]+256u*src[1]),last=sample;
    for(unsigned i=0;i<16;i++){
        if(i){
            unsigned code=(src[3+(i-1)/2]>>(((i-1)%2)*4))&15u;
            int step=uab_ima_steps[step_index];
            int delta=(step>>3)+((code&1)?step>>2:0)+((code&2)?step>>1:0)+((code&4)?step:0);
            sample+=(code&8)?-delta:delta;
            if(sample>32767)sample=32767;
            if(sample< -32768)sample=-32768;
            int next=(int)step_index+uab_ima_index[code];
            step_index=next<0?0:next>88?88:(unsigned)next;
        }
        for(unsigned k=1;k<=3;k++){
            uint16_t value=(uint16_t)(last+(sample-last)*(int)k/3);
            unsigned offset=48+6*i+2*(k-1);
            data[offset]=(uint8_t)value;data[offset+1]=(uint8_t)(value>>8);
        }
        last=sample;
    }
    return true;
}
int uab_bt_media_read(unsigned ch,uint32_t connection,uint8_t *data,unsigned capacity){
    media_t *m=media(ch);
    if(!connection||connection!=m->connection)return 0;
    uint8_t *rx=rx_buffer(m);
    unsigned n=0;
    if(m->used>=48){
        n=48u+((unsigned)rx[36]<<8)+rx[37];
        bool voice=ch==UAB_BT_CAPTURE && n==224 && rx[38]==1 && rx[39]==16 &&
                   !read_be(rx+6,2)&&read_be(rx+28,4)==48000 && read_be(rx+32,2)==48&&rx[34]==1&&rx[35]==1;
        if(memcmp(rx,ch==UAB_BT_PLAYBACK?"UABA":"UABM",4)||rx[4]!=1||rx[5]!=48||
           (voice?144u:n)>capacity||(!voice&&n!=48)){drop_media(m);return 0;}
        if(m->used>=n){
            if(voice){
                if(!expand_voice(rx,m->part,data)){drop_media(m);return 0;}
                if(++m->part<16)return 144;
                m->part=0;
            }else memcpy(data,rx,n);
            m->used-=n;memmove(rx,rx+n,m->used);
            if(voice)n=144;
        }else n=0;
    }
    grant_consumed(m);
    return (int)n;
}

static void clear_channel(void){
    opened=accepted=false;
    cid=input_at=input_length=output_length=0;
    uab_secure_zero(input,sizeof(input));
}
static void packet_handler(uint8_t type,uint16_t source,uint8_t *packet,uint16_t size){
    if(type==RFCOMM_DATA_PACKET){
        if(source!=cid || !opened)return;
        if(input_length || size>sizeof(input)){uab_bt_close();return;}
        memcpy(input,packet,size);input_at=0;input_length=size;
        if(!size)rfcomm_grant_credits(cid,1);
        return;
    }
    if(type!=HCI_EVENT_PACKET)return;
    uint16_t incoming;
    switch(hci_event_packet_get_type(packet)){
    case RFCOMM_EVENT_INCOMING_CONNECTION:
        incoming=rfcomm_event_incoming_connection_get_rfcomm_cid(packet);
        if(suspended || cid)rfcomm_decline_connection(incoming);
        else {cid=incoming;rfcomm_accept_connection(cid);}
        break;
    case RFCOMM_EVENT_CHANNEL_OPENED:
        if(rfcomm_event_channel_opened_get_rfcomm_cid(packet)!=cid)break;
        if(rfcomm_event_channel_opened_get_status(packet)){clear_channel();break;}
        negotiated_mtu=rfcomm_event_channel_opened_get_max_frame_size(packet);
        opened=accepted=true;
        break;
    case RFCOMM_EVENT_CAN_SEND_NOW:
        if(rfcomm_event_can_send_now_get_rfcomm_cid(packet)==cid && output_length){
            uint16_t n=output_length;output_length=0;
            if(rfcomm_send(cid,output,n))uab_bt_close();
        }
        break;
    case RFCOMM_EVENT_CHANNEL_CLOSED:
        if(rfcomm_event_channel_closed_get_rfcomm_cid(packet)==cid)clear_channel();
        break;
    default:break;
    }
}
void uab_bt_set_identity(const char *id){snprintf(name,sizeof(name),"SoundConvert-%s",id);}
void uab_bt_start(void){
    suspended=false;
    clear_channel();
    gap_set_security_level(LEVEL_2);
    l2cap_init();rfcomm_init();sdp_init();
    gap_ssp_set_io_capability(SSP_IO_CAPABILITY_NO_INPUT_NO_OUTPUT);
    gap_ssp_set_auto_accept(1);
    rfcomm_register_service_with_initial_credits(packet_handler,channel,mtu,1);
    rfcomm_register_service_with_initial_credits(playback_handler,UAB_BT_PLAYBACK,audio_mtu,1);
    rfcomm_register_service_with_initial_credits(microphone_handler,UAB_BT_CAPTURE,mtu,capture_credits);
    spp_create_sdp_record(service,sdp_create_service_record_handle(),channel,"SoundConvert Control");
    sdp_register_service(service);
    gap_set_local_name(name);gap_discoverable_control(1);
    hci_power_control(HCI_POWER_ON);
}
void uab_bt_set_suspended(bool value){
    if(suspended==value)return;
    suspended=value;
    if(value){
        drop_media(&playback);drop_media(&microphone);
        uab_bt_close();
        clear_channel();
    }
    hci_power_control(value?HCI_POWER_OFF:HCI_POWER_ON);
}
void uab_bt_stop(void){drop_media(&playback);drop_media(&microphone);clear_channel();sdp_deinit();rfcomm_deinit();l2cap_deinit();}
void uab_bt_close(void){if(cid){opened=false;rfcomm_disconnect(cid);}}
uab_net_state_t uab_bt_state(void){return opened?UAB_NET_TCP:UAB_NET_CLOSED;}
bool uab_bt_accept(void){bool result=accepted;accepted=false;return result;}
unsigned uab_bt_available(void){return input_length;}
int uab_bt_read(uint8_t *out,unsigned size){
    if(size>input_length)size=input_length;
    memcpy(out,input+input_at,size);
    uab_secure_zero(input+input_at,size);
    input_at+=size;input_length-=size;
    if(size&&!input_length)rfcomm_grant_credits(cid,1);
    return size;
}
int uab_bt_write(const uint8_t *data,unsigned size){
    if(!opened)return -1;
    if(output_length)return 0;
    if(size>negotiated_mtu)size=negotiated_mtu;
    if(size>sizeof(output))size=sizeof(output);
    memcpy(output,data,size);output_length=size;
    if(rfcomm_request_can_send_now_event(cid)){output_length=0;return -1;}
    return size;
}
