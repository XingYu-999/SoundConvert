#pragma once
#include <stdint.h>
uint32_t btstack_run_loop_get_time_ms(void);
typedef void (*bt_handler_t)(uint8_t,uint16_t,uint8_t *,uint16_t);
enum { RFCOMM_DATA_PACKET=7,HCI_EVENT_PACKET=4,RFCOMM_EVENT_INCOMING_CONNECTION=1,RFCOMM_EVENT_CHANNEL_OPENED,
       RFCOMM_EVENT_CHANNEL_CLOSED,RFCOMM_EVENT_CAN_SEND_NOW,LEVEL_2=2,SSP_IO_CAPABILITY_NO_INPUT_NO_OUTPUT=3,HCI_POWER_OFF=0,HCI_POWER_ON=1 };
static inline uint16_t event_cid(const uint8_t *p){return p[1];}
#define rfcomm_event_channel_opened_get_rfcomm_cid event_cid
#define rfcomm_event_channel_closed_get_rfcomm_cid event_cid
#define rfcomm_event_incoming_connection_get_rfcomm_cid event_cid
#define rfcomm_event_can_send_now_get_rfcomm_cid event_cid
#define hci_event_packet_get_type(p) ((p)[0])
#define rfcomm_event_channel_opened_get_status(p) ((p)[2])
#define rfcomm_event_channel_opened_get_max_frame_size(p) ((p)[3])
void l2cap_init(void),rfcomm_init(void),sdp_init(void),l2cap_deinit(void),rfcomm_deinit(void),sdp_deinit(void);
void gap_set_security_level(int level),gap_ssp_set_io_capability(int io),gap_ssp_set_auto_accept(int yes);
void gap_set_local_name(const char *name),gap_discoverable_control(int yes),hci_power_control(int on);
void gap_local_bd_addr(uint8_t address[6]);
void rfcomm_accept_connection(uint16_t cid),rfcomm_decline_connection(uint16_t cid),rfcomm_disconnect(uint16_t cid);
void rfcomm_register_service_with_initial_credits(bt_handler_t fn,int channel,int mtu,int credits);
void spp_create_sdp_record(uint8_t *record,unsigned handle,int channel,const char *name);
unsigned sdp_create_service_record_handle(void);
void sdp_register_service(uint8_t *record),rfcomm_grant_credits(uint16_t cid,int credits);
int rfcomm_request_can_send_now_event(uint16_t cid),rfcomm_send(uint16_t cid,uint8_t *bytes,uint16_t size);
