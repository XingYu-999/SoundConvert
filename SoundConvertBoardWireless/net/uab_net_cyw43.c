/* NO_SYS/lwIP RAW: every entry and callback is owned by Core1. */
#include "uab_net.h"
#include "uab_bluetooth.h"
#include "board/board_config.h"
#include "pico/cyw43_arch.h"
#include "pico/rand.h"
#include "lwip/tcp.h"
#include "lwip/udp.h"
#include "lwip/dhcp.h"
#include "lwip/prot/dhcp.h"
#include "lwip/dns.h"
#include <string.h>
typedef struct {
    uab_net_state_t state;
    struct udp_pcb *udp;
    struct tcp_pcb *tcp;
    uint16_t port,used,read;
    uint8_t bytes[6144],peer[4];
    bool accepted;
} endpoint_t;
/* Only TCP endpoints require a byte queue. Other slots do not allocate one. */
static endpoint_t controls[2];
static struct { struct udp_pcb *pcb; uint16_t port; } datagrams[8];
static struct tcp_pcb *listener;
static struct { bool used; uint8_t endpoint,ip[4];uint16_t port,size;uint32_t order;uint8_t data[1600]; } packets[16];
static uint32_t order;
static uab_net_link_t link={.stage="UNCONFIGURED",.error="OK",.generation=1};
static uab_wifi_config_t wifi;
static bool initialized,associating,addressing,suspended,scan_active,control_only;
static uint64_t deadline,retry_at,scan_deadline;
static unsigned backoff;
static uab_wifi_scan_result_t scan[32];static unsigned scan_count;
static uint64_t ms(void){return time_us_64()/1000;}
/* LED1 is on the RM2 bus. Only change its GPIO on an edge, never per audio packet. */
enum { LED_SOLID = 0, LED_FAST_HALF_MS = 125, LED_SLOW_HALF_MS = 500 };
static struct {
    unsigned half_period_ms;
    uint64_t due_ms;
    bool known, on;
} wifi_led;
static void update_wifi_led(uint64_t now){
    unsigned half_period = LED_SLOW_HALF_MS;
    if(scan_active || associating || addressing)half_period = LED_FAST_HALF_MS;
    else if(link.ready)half_period = LED_SOLID;

    bool changed = wifi_led.half_period_ms != half_period;
    if(!changed && now < wifi_led.due_ms)return;
    /* Each new pattern starts lit, including the first one after power-up. */
    bool on = changed || !wifi_led.known || half_period == LED_SOLID || !wifi_led.on;
    wifi_led.half_period_ms = half_period;
    if(!wifi_led.known || wifi_led.on != on){
        if(cyw43_gpio_set(&cyw43_state,CYW43_WL_GPIO_LED_PIN,on)){
            wifi_led.known = false;
            wifi_led.due_ms = now + 250;
            return;
        }
        wifi_led.known = true;
        wifi_led.on = on;
    }
    wifi_led.due_ms = half_period ? now + half_period : UINT64_MAX;
}
static endpoint_t *control(unsigned n){return n==2?&controls[0]:n==6?&controls[1]:NULL;}
static void from_ip(uint8_t out[4],const ip4_addr_t *a){memcpy(out,&a->addr,4);}
static ip_addr_t to_ip(const uint8_t bytes[4]){ip_addr_t a;IP_ADDR4(&a,bytes[0],bytes[1],bytes[2],bytes[3]);return a;}
static void tcp_error(void *arg,err_t error){(void)error;endpoint_t *e=arg;e->tcp=NULL;e->state=UAB_NET_CLOSED;e->used=e->read=0;}
static err_t tcp_receive(void *arg,struct tcp_pcb *pcb,struct pbuf *p,err_t error){
    endpoint_t *e=arg;
    if(e->tcp!=pcb){if(p)pbuf_free(p);return ERR_OK;}
    if(!p){e->state=UAB_NET_PEER_CLOSED;return ERR_OK;}
    if(error!=ERR_OK)return error;
    if(p->tot_len>sizeof(e->bytes)-e->used)return ERR_MEM; /* lwIP retains p */
    unsigned at=(e->read+e->used)%sizeof(e->bytes),n=p->tot_len;
    unsigned first=n;if(first>sizeof(e->bytes)-at)first=sizeof(e->bytes)-at;
    pbuf_copy_partial(p,e->bytes+at,first,0);pbuf_copy_partial(p,e->bytes,n-first,first);e->used+=n;
    pbuf_free(p);return ERR_OK; /* recved only after outer loop consumes */
}
static err_t tcp_accept_client(void *arg,struct tcp_pcb *pcb,err_t error){
    (void)arg;if(error!=ERR_OK)return error;
    endpoint_t *e=NULL;for(unsigned i=0;i<2;i++)if(controls[i].state==UAB_NET_LISTEN){e=&controls[i];break;}
    if(!e){tcp_abort(pcb);return ERR_ABRT;}
    e->tcp=pcb;e->state=UAB_NET_TCP;e->accepted=true;e->used=e->read=0;
    from_ip(e->peer,ip_2_ip4(&pcb->remote_ip));tcp_arg(pcb,e);tcp_recv(pcb,tcp_receive);tcp_err(pcb,tcp_error);tcp_nagle_disable(pcb);return ERR_OK;
}
static void udp_receive(void *arg,struct udp_pcb *pcb,struct pbuf *p,const ip_addr_t *peer,u16_t port){
    unsigned endpoint=(unsigned)(uintptr_t)arg;
    if(!p)return;
    if(endpoint>=8 || datagrams[endpoint].pcb!=pcb || p->tot_len>1600){link.rx_dropped++;pbuf_free(p);return;}
    unsigned queued=0;for(unsigned i=0;i<16;i++)if(packets[i].used&&packets[i].endpoint==endpoint)queued++;
    if(queued>=(endpoint==1||endpoint==5?6u:2u)){link.rx_dropped++;pbuf_free(p);return;}
    for(unsigned i=0;i<16;i++)if(!packets[i].used){
        packets[i].used=true;packets[i].endpoint=endpoint;packets[i].size=p->tot_len;packets[i].port=port;packets[i].order=++order;
        from_ip(packets[i].ip,ip_2_ip4(peer));pbuf_copy_partial(p,packets[i].data,p->tot_len,0);pbuf_free(p);return;
    }
    link.rx_dropped++;pbuf_free(p);
}
const uab_net_link_t *uab_net_link_snapshot(void){return &link;}
uab_net_state_t uab_net_state(unsigned n){endpoint_t *e=control(n);return e?e->state:n<8&&datagrams[n].pcb?UAB_NET_UDP:UAB_NET_CLOSED;}
uint16_t uab_net_port(unsigned n){endpoint_t *e=control(n);return e?e->port:n<8?datagrams[n].port:0;}
void uab_net_close(unsigned n){
    endpoint_t *e=control(n);
    if(e){if(e->tcp){tcp_arg(e->tcp,NULL);tcp_recv(e->tcp,NULL);tcp_err(e->tcp,NULL);tcp_abort(e->tcp);}memset(e,0,sizeof(*e));}
    if(n<8){if(datagrams[n].pcb)udp_remove(datagrams[n].pcb);memset(&datagrams[n],0,sizeof(datagrams[n]));}
    for(unsigned i=0;i<16;i++)if(packets[i].endpoint==n)packets[i].used=false;
}
bool uab_net_udp_open(unsigned n,uint16_t port){
    if(n>=8 || control(n))return false;uab_net_close(n);struct udp_pcb *p=udp_new_ip_type(IPADDR_TYPE_V4);if(!p)return false;
    if(udp_bind(p,IP_ANY_TYPE,port)!=ERR_OK){udp_remove(p);return false;}
    // Endpoint 1 carries real-time playback, including negotiated ports.
    // Ask DSCP-aware APs for expedited forwarding; leave discovery and
    // management traffic at their default priority. ECN remains zero.
    if(n==1)p->tos=46u<<2;
    ip_set_option(p,SOF_BROADCAST);datagrams[n].pcb=p;datagrams[n].port=p->local_port;udp_recv(p,udp_receive,(void*)(uintptr_t)n);return true;
}
int uab_net_udp_receive(unsigned n,uint8_t *out,unsigned cap,uint8_t ip[4],uint16_t *port){
    int best=-1;for(unsigned i=0;i<16;i++)if(packets[i].used&&packets[i].endpoint==n&&(best<0||(int32_t)(packets[i].order-packets[best].order)<0))best=i;
    if(best<0)return 0;unsigned size=packets[best].size;packets[best].used=false;
    if(size>cap){link.rx_dropped++;return 0;}memcpy(out,packets[best].data,size);memcpy(ip,packets[best].ip,4);*port=packets[best].port;return (int)size;
}
uab_net_result_t uab_net_udp_submit(unsigned n,const uint8_t *data,unsigned size,const uint8_t ip[4],uint16_t port){
    if(!link.ready)return UAB_NET_LINK_DOWN;if(n>=8||!datagrams[n].pcb)return UAB_NET_FATAL;if(size>1600)return UAB_NET_TOO_LARGE;
    struct pbuf *p=pbuf_alloc(PBUF_TRANSPORT,size,PBUF_RAM);if(!p){link.tx_rejected++;return UAB_NET_WOULD_BLOCK;}
    pbuf_take(p,data,size);ip_addr_t dest=to_ip(ip);err_t result=udp_sendto(datagrams[n].pcb,p,&dest,port);pbuf_free(p);
    if(result==ERR_OK){link.tx_submitted++;return UAB_NET_ACCEPTED;}link.tx_rejected++;return result==ERR_MEM||result==ERR_BUF?UAB_NET_WOULD_BLOCK:UAB_NET_LINK_DOWN;
}
void uab_net_tcp_listen(unsigned n,uint16_t port){
    endpoint_t *e=control(n);if(!e)return;
    if(!listener){struct tcp_pcb *p=tcp_new_ip_type(IPADDR_TYPE_V4);if(!p)return;
        if(tcp_bind(p,IP_ANY_TYPE,port)!=ERR_OK){tcp_abort(p);return;}
        listener=tcp_listen_with_backlog(p,2);if(!listener){tcp_abort(p);return;}tcp_accept(listener,tcp_accept_client);}
    e->port=port;e->state=UAB_NET_LISTEN;
}
bool uab_net_tcp_accept_event(unsigned n,uint8_t peer[4]){endpoint_t *e=control(n);if(!e||!e->accepted)return false;e->accepted=false;memcpy(peer,e->peer,4);return true;}
unsigned uab_net_available(unsigned n){endpoint_t *e=control(n);return e?e->used:0;}
int uab_net_tcp_receive(unsigned n,uint8_t *out,unsigned cap){
    endpoint_t *e=control(n);if(!e||!e->tcp)return -1;unsigned size=e->used;if(size>cap)size=cap;
    for(unsigned i=0;i<size;i++)out[i]=e->bytes[(e->read+i)%sizeof(e->bytes)];e->read=(e->read+size)%sizeof(e->bytes);e->used-=size;tcp_recved(e->tcp,size);return (int)size;
}
int uab_net_tcp_send(unsigned n,const uint8_t *data,unsigned size){
    endpoint_t *e=control(n);if(!e||!e->tcp||e->state!=UAB_NET_TCP)return -1;
    if(size>tcp_sndbuf(e->tcp))size=tcp_sndbuf(e->tcp);if(!size)return 0;
    err_t error=tcp_write(e->tcp,data,size,TCP_WRITE_FLAG_COPY);if(error!=ERR_OK)return error==ERR_MEM?0:-1;
    tcp_output(e->tcp);return (int)size;
}
static uint32_t country(void){return CYW43_COUNTRY(wifi.country[0]?wifi.country[0]:'X',wifi.country[1]?wifi.country[1]:'X',0);}
static void close_wifi(void){
    for(unsigned i=0;i<8;i++)uab_net_close(i);
    if(listener){tcp_close(listener);listener=NULL;}
    associating=addressing=scan_active=false;link.ready=link.linked=false;
}
void uab_net_shutdown(void){
    close_wifi();
    if(initialized){
#if CYW43_ENABLE_BLUETOOTH
        uab_bt_stop();
#endif
        cyw43_arch_deinit();initialized=false;
    }
}
static bool initialize(void){
    if(!uab_board_flash_valid()){link.stage="FAULT";link.error="BOARD_FLASH_MISMATCH";return false;}
#if UAB_USB_ONLY
    link.stage="USB_ONLY";link.error="NOT_SUPPORTED";return false;
#else
    if(cyw43_arch_init_with_country(country())){link.stage="FAULT";link.error="DRIVER_FAULT";return false;}
    initialized=true;
    wifi_led.known=false;wifi_led.due_ms=0;
    update_wifi_led(ms());
#if CYW43_ENABLE_BLUETOOTH
    uab_bt_start();
    if(suspended)uab_bt_set_suspended(true);
#endif
    return true;
#endif
}
bool uab_net_configure(const uab_wifi_config_t *c){
    if(uab_wifi_config_validate(c,true))return false;
    uab_wifi_config_t copy=*c;
    close_wifi();
    if(initialized && !suspended)cyw43_arch_disable_sta_mode();
    uab_secure_zero(&wifi,sizeof(wifi));wifi=copy;uab_secure_zero(&copy,sizeof(copy));memset(&link.address,0,sizeof(link.address));link.generation++;
    link.error="OK";retry_at=0;backoff=0;
    if(!initialized && !initialize())return false;
    if(suspended){link.stage="SUSPENDED";return true;}
    cyw43_wifi_set_up(&cyw43_state,CYW43_ITF_STA,true,country());
    control_only=false;
    cyw43_wifi_pm(&cyw43_state,CYW43_NO_POWERSAVE_MODE);
    cyw43_wifi_get_mac(&cyw43_state,CYW43_ITF_STA,link.address.mac);
    cyw43_state.netif[CYW43_ITF_STA].hostname="SoundConvert-W";
    link.stage=wifi.ssid_len?"IDLE":"UNCONFIGURED";return true;
}
bool uab_net_init(const uab_wifi_config_t *c){return uab_net_configure(c);}
static void fail(const char *reason){
    link.ready=link.linked=false;link.error=reason;link.stage="BACKOFF";link.generation++;associating=addressing=false;
    cyw43_wifi_leave(&cyw43_state,CYW43_ITF_STA);
    unsigned seconds=backoff<5?(1u<<backoff++):30;retry_at=ms()+seconds*1000+get_rand_32()%250;
    memset(link.address.ip,0,4);
}
void uab_net_set_suspended(bool value){
    if(value==suspended)return;
    suspended=value;
    if(suspended){
        close_wifi();
        if(initialized){
            /* Suspend network services, keeping the RM2 GPIO available for LED1. */
            cyw43_wifi_pm(&cyw43_state,CYW43_DEFAULT_PM);
            cyw43_arch_disable_sta_mode();
#if CYW43_ENABLE_BLUETOOTH
            uab_bt_set_suspended(true);
#endif
        }
        memset(link.address.ip,0,sizeof(link.address.ip));
        link.stage="SUSPENDED";link.generation++;
    }else{
#if CYW43_ENABLE_BLUETOOTH
        if(initialized)uab_bt_set_suspended(false);
#endif
        uab_net_configure(&wifi);
    }
}
static void poll_wifi(uint64_t now){
    if(scan_active){if(!cyw43_wifi_scan_active(&cyw43_state))scan_active=false;else if(now>scan_deadline){scan_active=false;/* restart at next operation to cancel safely */uab_net_configure(&wifi);link.error="SCAN_TIMEOUT";}}
    if(!wifi.ssid_len || scan_active)return;
    int status=cyw43_tcpip_link_status(&cyw43_state,CYW43_ITF_STA);
    if(link.ready && status!=CYW43_LINK_UP){fail("LINK_LOST");return;}
    if(!associating&&!addressing&&!link.ready){
        if(now<retry_at)return;
        /* Explicit lengths support raw and embedded-NUL SSIDs. Driver accepts hex PSK. */
        int result=cyw43_wifi_join(&cyw43_state,wifi.ssid_len,wifi.ssid,wifi.password_len,wifi.password,wifi.security?CYW43_AUTH_WPA2_AES_PSK:CYW43_AUTH_OPEN,wifi.bssid_set?wifi.bssid:NULL,CYW43_CHANNEL_NONE);
        link.attempts++;if(result){fail("DRIVER_FAULT");return;}associating=true;link.stage="ASSOCIATING";deadline=now+20000;return;
    }
    if(status==CYW43_LINK_BADAUTH){fail("AUTH_FAILED");return;}if(status==CYW43_LINK_NONET){fail("AP_NOT_FOUND");return;}if(status==CYW43_LINK_FAIL){fail("LINK_LOST");return;}
    if(associating&&(status==CYW43_LINK_JOIN||status==CYW43_LINK_NOIP||status==CYW43_LINK_UP)){associating=false;addressing=true;link.linked=true;link.stage="ADDRESSING";deadline=now+30000;}
    /* DHCP supplies an address only after lwIP's RFC5227 ACD succeeds. */
    struct netif *n=&cyw43_state.netif[CYW43_ITF_STA];
    struct dhcp *d=netif_dhcp_data(n);if(d&&d->state==DHCP_STATE_BACKING_OFF){link.error="IP_CONFLICT";link.stage="ADDRESSING";}
    if(addressing && status==CYW43_LINK_UP && dhcp_supplied_address(n)){
        from_ip(link.address.ip,netif_ip4_addr(n));from_ip(link.address.sn,netif_ip4_netmask(n));from_ip(link.address.gw,netif_ip4_gw(n));from_ip(link.address.dns,ip_2_ip4(dns_getserver(0)));
        link.ready=link.linked=true;addressing=false;link.stage="READY";link.error="OK";backoff=0;
        // Sample once at association. An RSSI ioctl during playback can wait for the radio.
        if(cyw43_wifi_get_rssi(&cyw43_state,&link.join_rssi_dbm))link.join_rssi_dbm=0;
    } else if((associating||addressing)&&now>deadline)fail(addressing?"DHCP_TIMEOUT":"AP_NOT_FOUND");
}
void uab_net_poll(void){
    if(!initialized)return;
    uint32_t began=time_us_32();
    cyw43_arch_poll();
    unsigned duration=time_us_32()-began;
    if(duration>link.poll_max_us)link.poll_max_us=duration;
    uint64_t now=ms();
    if(!suspended)poll_wifi(now);
#if CYW43_ENABLE_BLUETOOTH
    // When media owns the radio, Wi-Fi only has intermittent control
    // traffic. Restore the normal streaming policy on channel close.
    if(!suspended&&link.ready){
        bool media=uab_bt_media_active();
        if(media!=control_only){
            control_only=media;
            cyw43_wifi_pm(&cyw43_state,media?CYW43_DEFAULT_PM:CYW43_NO_POWERSAVE_MODE);
        }
    }
#endif
    update_wifi_led(now);
}
static int scan_result(void *arg,const cyw43_ev_scan_result_t *r){
    (void)arg;if(!r||!scan_active)return 0;unsigned i;for(i=0;i<scan_count;i++)if(!memcmp(scan[i].bssid,r->bssid,6))break;
    if(i>=32)return 0;if(i==scan_count)scan_count++;scan[i].ssid_len=r->ssid_len>32?32:r->ssid_len;memcpy(scan[i].ssid,r->ssid,scan[i].ssid_len);memcpy(scan[i].bssid,r->bssid,6);scan[i].rssi=r->rssi;scan[i].channel=r->channel;scan[i].auth=r->auth_mode;return 0;
}
const char *uab_wifi_scan_start(void){
    if(!initialized)return "DRIVER_FAULT";if(suspended||scan_active||associating||addressing)return "BUSY";
    scan_count=0;scan_active=true;scan_deadline=ms()+10000;cyw43_wifi_scan_options_t options={0};
    if(cyw43_wifi_scan(&cyw43_state,&options,NULL,scan_result)){scan_active=false;return "DRIVER_FAULT";}return NULL;
}
unsigned uab_wifi_scan_results(unsigned cursor,uab_wifi_scan_result_t *out,unsigned cap,bool *done){
    *done=!scan_active && cursor+cap>=scan_count;if(cursor>=scan_count)return 0;unsigned n=scan_count-cursor;if(n>cap)n=cap;memcpy(out,scan+cursor,n*sizeof(*out));return n;
}
