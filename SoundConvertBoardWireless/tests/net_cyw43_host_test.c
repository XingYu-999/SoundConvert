/* Production RAW backend, fake hardware and lwIP allocation/PCB boundary. */
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#define CYW43_ENABLE_BLUETOOTH 1
#include "../net/uab_net_cyw43.c"
#include "../config/uab_wifi_config.c"
bool uab_board_flash_valid(void){return true;}
cyw43_t cyw43_state;
static uint64_t fake_us;
static unsigned checks,frees,allocs,aborts,received,sent,joins,initializations;
static int status;static bool dhcp_ok,scan_busy,write_fail;static err_t send_result;
static bool led_on,led_write_fail,sta_up,bt_awake;
static unsigned led_writes,bt_starts,pm_mode;
#define CHECK(x) do{checks++;assert(x);}while(0)
uint64_t time_us_64(void){return fake_us;}uint32_t time_us_32(void){return (uint32_t)fake_us;}
uint32_t get_rand_32(void){return 0;}uint64_t get_rand_64(void){return 42;}
int cyw43_arch_init_with_country(uint32_t c){(void)c;initializations++;return 0;}
void cyw43_arch_enable_sta_mode(void){}void cyw43_arch_deinit(void){}void cyw43_arch_poll(void){fake_us+=50;}
void cyw43_arch_disable_sta_mode(void){sta_up=false;status=CYW43_LINK_DOWN;}
void cyw43_wifi_set_up(cyw43_t*s,int itf,bool up,uint32_t c){(void)s;(void)itf;(void)c;sta_up=up;}
static bool media_active;
bool uab_bt_media_active(void){return media_active;}
void uab_bt_start(void){bt_starts++;bt_awake=true;}
void uab_bt_set_suspended(bool value){bt_awake=!value;}
void uab_bt_stop(void){bt_awake=false;}
int cyw43_wifi_pm(cyw43_t*s,unsigned mode){(void)s;pm_mode=mode;return 0;}
int cyw43_gpio_set(cyw43_t*s,int gpio,bool value){
    CHECK(s==&cyw43_state && initialized && gpio==0);
    led_writes++;
    if(led_write_fail)return -1;
    led_on=value;return 0;
}
int cyw43_wifi_get_mac(cyw43_t*s,unsigned itf,uint8_t mac[6]){(void)s;(void)itf;memcpy(mac,"123456",6);return 0;}
int cyw43_wifi_leave(cyw43_t*s,unsigned itf){(void)s;(void)itf;status=0;return 0;}
int cyw43_tcpip_link_status(cyw43_t*s,unsigned itf){(void)s;(void)itf;return status;}
int cyw43_wifi_join(cyw43_t*s,size_t n,const uint8_t*ssid,size_t key_n,const uint8_t*key,uint32_t auth,const uint8_t*bssid,uint32_t channel){(void)s;(void)key_n;(void)key;(void)auth;(void)bssid;(void)channel;CHECK(n==3&&!memcmp(ssid,"a\0b",3));joins++;return 0;}
bool cyw43_wifi_scan_active(cyw43_t*s){(void)s;return scan_busy;}
int cyw43_wifi_scan(cyw43_t*s,cyw43_wifi_scan_options_t*o,void*a,int(*cb)(void*,const cyw43_ev_scan_result_t*)){(void)s;(void)o;(void)a;(void)cb;scan_busy=true;return 0;}
struct pbuf *pbuf_alloc(int l,unsigned n,int t){(void)l;(void)t;struct pbuf*p=calloc(1,sizeof(*p));assert(p);p->len=p->tot_len=n;p->payload=malloc(n?n:1);allocs++;return p;}
void pbuf_free(struct pbuf*p){while(p){struct pbuf*q=p->next;free(p->payload);free(p);p=q;frees++;}}
unsigned pbuf_copy_partial(const struct pbuf*p,void*out,unsigned n,unsigned offset){unsigned copied=0;while(p&&n){if(offset>=p->len){offset-=p->len;p=p->next;continue;}unsigned take=p->len-offset;if(take>n)take=n;memcpy((uint8_t*)out+copied,p->payload+offset,take);n-=take;copied+=take;offset=0;p=p->next;}return copied;}
void pbuf_take(struct pbuf*p,const void*in,unsigned n){memcpy(p->payload,in,n);}
struct tcp_pcb *tcp_new_ip_type(int t){(void)t;return calloc(1,sizeof(struct tcp_pcb));}
err_t tcp_bind(struct tcp_pcb*p,const ip_addr_t*ip,unsigned port){(void)ip;p->local_port=port;return 0;}
struct tcp_pcb *tcp_listen_with_backlog(struct tcp_pcb*p,unsigned count){(void)count;return p;}
void tcp_accept(struct tcp_pcb*p,err_t(*cb)(void*,struct tcp_pcb*,err_t)){(void)p;(void)cb;}
void tcp_arg(struct tcp_pcb*p,void*a){p->arg=a;}
void tcp_recv(struct tcp_pcb*p,err_t(*cb)(void*,struct tcp_pcb*,struct pbuf*,err_t)){(void)p;(void)cb;}
void tcp_err(struct tcp_pcb*p,void(*cb)(void*,err_t)){(void)p;(void)cb;}
void tcp_abort(struct tcp_pcb*p){aborts++;free(p);}
err_t tcp_close(struct tcp_pcb*p){free(p);return 0;}
void tcp_nagle_disable(struct tcp_pcb*p){(void)p;}
unsigned tcp_sndbuf(struct tcp_pcb*p){(void)p;return 100;}
err_t tcp_write(struct tcp_pcb*p,const void*d,unsigned n,unsigned flags){(void)p;(void)d;CHECK(flags==TCP_WRITE_FLAG_COPY);if(write_fail)return ERR_MEM;sent+=n;return 0;}
err_t tcp_output(struct tcp_pcb*p){(void)p;return 0;}
void tcp_recved(struct tcp_pcb*p,unsigned n){(void)p;received+=n;}
struct udp_pcb *udp_new_ip_type(int type){(void)type;return calloc(1,sizeof(struct udp_pcb));}
err_t udp_bind(struct udp_pcb*p,const ip_addr_t*ip,unsigned port){(void)ip;p->local_port=port;return 0;}
void udp_remove(struct udp_pcb*p){free(p);}
void udp_recv(struct udp_pcb*p,void(*cb)(void*,struct udp_pcb*,struct pbuf*,const ip_addr_t*,u16_t),void*a){(void)p;(void)cb;(void)a;}
err_t udp_sendto(struct udp_pcb*p,struct pbuf*b,const ip_addr_t*ip,unsigned port){(void)p;(void)b;(void)ip;(void)port;return send_result;}
void ip_set_option(struct udp_pcb*p,unsigned opt){(void)p;(void)opt;}
struct dhcp *netif_dhcp_data(struct netif*n){(void)n;static struct dhcp d;return &d;}
bool dhcp_supplied_address(struct netif*n){(void)n;return dhcp_ok;}
const ip_addr_t *dns_getserver(unsigned n){(void)n;static ip_addr_t ip;return &ip;}
static struct pbuf *chain(void){struct pbuf*p=pbuf_alloc(0,3,0);p->next=pbuf_alloc(0,3,0);p->tot_len=6;memcpy(p->payload,"abc",3);memcpy(p->next->payload,"def",3);return p;}
static void advance_ms(unsigned n){fake_us+=(uint64_t)n*1000;uab_net_poll();}
int main(void){
    uab_wifi_config_t blank={0},c={.ssid_len=3,.ssid={'a',0,'b'},.country="CN"};
    CHECK(uab_net_init(&blank)&&led_on&&led_writes==1);
    advance_ms(499);CHECK(led_on&&led_writes==1);
    advance_ms(1);CHECK(!led_on);advance_ms(500);CHECK(led_on);
    CHECK(uab_wifi_scan_start()==NULL);uab_net_poll();advance_ms(125);CHECK(!led_on);
    scan_busy=false;uab_net_poll();CHECK(led_on);
    CHECK(uab_net_configure(&c));uab_net_poll();CHECK(joins==1&&!link.ready&&led_on);
    advance_ms(125);CHECK(!led_on);
    status=CYW43_LINK_UP;uab_net_poll();CHECK(!link.ready&&addressing);
    advance_ms(125);CHECK(led_on);advance_ms(125);CHECK(!led_on);
    dhcp_ok=true;IP_ADDR4(&cyw43_state.netif[0].ip,192,168,1,5);
    led_write_fail=true;uab_net_poll();CHECK(link.ready&&link.address.ip[3]==5&&!led_on);
    unsigned attempts=led_writes;led_write_fail=false;
    advance_ms(240);CHECK(led_writes==attempts);advance_ms(10);CHECK(led_on&&led_writes==attempts+1);
    unsigned steady_writes=led_writes;for(unsigned i=0;i<500;i++)advance_ms(20);
    CHECK(led_on&&led_writes==steady_writes);
    media_active=true;uab_net_poll();CHECK(pm_mode==CYW43_DEFAULT_PM);
    media_active=false;uab_net_poll();CHECK(pm_mode==CYW43_NO_POWERSAVE_MODE);
    uint8_t ip[4]={192,168,1,10},out[2000],peer[4];uint16_t port;CHECK(uab_net_udp_open(1,49162));
    CHECK(datagrams[1].pcb->tos==0xb8);
    CHECK(uab_net_udp_open(1,53007)&&datagrams[1].pcb->tos==0xb8);
    CHECK(uab_net_udp_open(4,49160)&&datagrams[4].pcb->tos==0);
    for(unsigned i=0;i<17;i++){ip_addr_t addr=to_ip(ip);udp_receive((void*)1,datagrams[1].pcb,chain(),&addr,50000);}
    CHECK(link.rx_dropped==11&&allocs==frees);CHECK(uab_net_udp_receive(1,out,2,peer,&port)==0);CHECK(link.rx_dropped==12);
    CHECK(uab_net_udp_receive(1,out,sizeof(out),peer,&port)==6&&!memcmp(out,"abcdef",6)&&port==50000);
    CHECK(uab_net_udp_submit(1,out,6,ip,50000)==UAB_NET_ACCEPTED);send_result=ERR_MEM;CHECK(uab_net_udp_submit(1,out,6,ip,50000)==UAB_NET_WOULD_BLOCK);CHECK(allocs==frees);
    CHECK(uab_net_udp_submit(1,out,1601,ip,50000)==UAB_NET_TOO_LARGE);
    uab_net_tcp_listen(2,49161);uab_net_tcp_listen(6,49161);
    struct tcp_pcb *a=tcp_new_ip_type(0),*b=tcp_new_ip_type(0),*extra=tcp_new_ip_type(0);
    CHECK(tcp_accept_client(NULL,a,0)==0&&tcp_accept_client(NULL,b,0)==0);CHECK(tcp_accept_client(NULL,extra,0)==ERR_ABRT&&aborts==1);
    CHECK(tcp_receive(&controls[0],a,chain(),0)==0&&controls[0].used==6&&received==0);
    CHECK(uab_net_tcp_receive(2,out,4)==4&&!memcmp(out,"abcd",4)&&received==4);
    controls[0].used=6144;struct pbuf *held=chain();unsigned before=frees;CHECK(tcp_receive(&controls[0],a,held,0)==ERR_MEM&&frees==before);pbuf_free(held);controls[0].used=2;
    write_fail=true;CHECK(uab_net_tcp_send(2,out,10)==0);write_fail=false;CHECK(uab_net_tcp_send(2,out,200)==100&&sent==100);
    CHECK(tcp_receive(&controls[0],a,NULL,0)==0&&uab_net_state(2)==UAB_NET_PEER_CLOSED);uab_net_close(2);CHECK(uab_net_state(2)==UAB_NET_CLOSED);
    unsigned generation=link.generation;status=CYW43_LINK_DOWN;uab_net_poll();CHECK(!link.ready&&link.generation>generation&&!strcmp(link.error,"LINK_LOST"));
    advance_ms(500);CHECK(!led_on);
    fake_us+=31000000;uab_net_poll();status=CYW43_LINK_BADAUTH;uab_net_poll();CHECK(!strcmp(link.error,"AUTH_FAILED"));
    unsigned original_ssid=wifi.ssid_len,prior_joins=joins;
    uab_net_set_suspended(true);CHECK(initialized&&!sta_up&&!bt_awake&&pm_mode==CYW43_DEFAULT_PM);
    CHECK(!strcmp(uab_wifi_scan_start(),"BUSY"));CHECK(uab_net_configure(&c)&&!sta_up&&!bt_awake);
    advance_ms(500);CHECK(!led_on);advance_ms(500);CHECK(led_on&&joins==prior_joins);
    uab_net_set_suspended(false);CHECK(sta_up&&bt_awake&&wifi.ssid_len==original_ssid);
    CHECK(pm_mode==CYW43_NO_POWERSAVE_MODE&&initializations==1&&bt_starts==1);
    CHECK(uab_wifi_scan_start()==NULL);bool done;uab_wifi_scan_result_t results[4];CHECK(uab_wifi_scan_results(0,results,4,&done)==0&&!done);scan_busy=false;uab_net_poll();CHECK(!scan_active);
    uab_net_shutdown();unsigned stopped_writes=led_writes;advance_ms(500);CHECK(led_writes==stopped_writes);
    led_on=false;CHECK(uab_net_init(&blank)&&led_on&&led_writes==stopped_writes+1);
    uab_net_shutdown();CHECK(allocs==frees);printf("PASS: %u production lwIP RAW, Wi-Fi LED1, suspend/resume checks\n",checks);return 0;
}
