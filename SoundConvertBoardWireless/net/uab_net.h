#ifndef UAB_NET_H
#define UAB_NET_H
#include <stdbool.h>
#include <stdint.h>
#include "config/uab_wifi_config.h"
typedef enum { UAB_NET_CLOSED, UAB_NET_LISTEN, UAB_NET_TCP, UAB_NET_PEER_CLOSED, UAB_NET_UDP } uab_net_state_t;
typedef enum { UAB_NET_ACCEPTED, UAB_NET_WOULD_BLOCK, UAB_NET_LINK_DOWN, UAB_NET_TOO_LARGE, UAB_NET_FATAL } uab_net_result_t;
typedef struct { uint8_t mac[6],ip[4],sn[4],gw[4],dns[4]; } uab_net_address_t;
typedef struct { bool linked,ready; uint32_t generation,poll_max_us,rx_dropped,tx_submitted,tx_rejected,attempts; int32_t join_rssi_dbm; const char *stage,*error; uab_net_address_t address; } uab_net_link_t;
bool uab_net_init(const uab_wifi_config_t *config);
bool uab_net_configure(const uab_wifi_config_t *config);
void uab_net_poll(void);
void uab_net_shutdown(void);
const uab_net_link_t *uab_net_link_snapshot(void);
uab_net_state_t uab_net_state(unsigned endpoint);
uint16_t uab_net_port(unsigned endpoint);
void uab_net_close(unsigned endpoint);
bool uab_net_udp_open(unsigned endpoint,uint16_t port);
int uab_net_udp_receive(unsigned endpoint,uint8_t *data,unsigned capacity,uint8_t ip[4],uint16_t *port);
/* ACCEPTED copies to a pbuf owned by lwIP; no claim of delivery or SENDOK. */
uab_net_result_t uab_net_udp_submit(unsigned endpoint,const uint8_t *data,unsigned size,const uint8_t ip[4],uint16_t port);
void uab_net_tcp_listen(unsigned endpoint,uint16_t port);
bool uab_net_tcp_accept_event(unsigned endpoint,uint8_t peer[4]);
int uab_net_tcp_receive(unsigned endpoint,uint8_t *data,unsigned capacity);
int uab_net_tcp_send(unsigned endpoint,const uint8_t *data,unsigned size);
unsigned uab_net_available(unsigned endpoint);
typedef struct { uint8_t ssid[32],ssid_len,bssid[6]; int16_t rssi; uint8_t channel; uint32_t auth; } uab_wifi_scan_result_t;
const char *uab_wifi_scan_start(void);
unsigned uab_wifi_scan_results(unsigned cursor,uab_wifi_scan_result_t *out,unsigned capacity,bool *done);
void uab_net_set_suspended(bool suspended);
#endif
