#include "uab_bluetooth.h"
#include "btstack.h"
#include <stdio.h>
#include <string.h>

enum { channel = 1, mtu = 512 };
static uint8_t service[160], input[mtu], output[mtu];
static char name[64];
static uint16_t cid, negotiated_mtu, input_at, input_length, output_length;
static bool opened, accepted, suspended;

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
    spp_create_sdp_record(service,sdp_create_service_record_handle(),channel,"SoundConvert Control");
    sdp_register_service(service);
    gap_set_local_name(name);gap_discoverable_control(1);
    hci_power_control(HCI_POWER_ON);
}
void uab_bt_set_suspended(bool value){
    if(suspended==value)return;
    suspended=value;
    if(value){
        uab_bt_close();
        clear_channel();
    }
    hci_power_control(value?HCI_POWER_OFF:HCI_POWER_ON);
}
void uab_bt_stop(void){clear_channel();sdp_deinit();rfcomm_deinit();l2cap_deinit();}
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
