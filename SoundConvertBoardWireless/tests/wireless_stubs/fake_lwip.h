#ifndef UAB_FAKE_LWIP_H
#define UAB_FAKE_LWIP_H
#include <stdint.h>
#include <stdbool.h>
#include <stddef.h>
typedef int err_t;typedef uint16_t u16_t;
#define ERR_OK 0
#define ERR_MEM -1
#define ERR_BUF -2
#define ERR_ABRT -3
#define ERR_RTE -4
#define IPADDR_TYPE_V4 0
#define IP_ANY_TYPE NULL
#define PBUF_TRANSPORT 0
#define PBUF_RAM 0
#define SOF_BROADCAST 1
#define TCP_WRITE_FLAG_COPY 1
typedef struct {uint32_t addr;} ip4_addr_t;
typedef ip4_addr_t ip_addr_t;
#define IP_ADDR4(p,a,b,c,d) ((p)->addr=(uint32_t)(a)|((uint32_t)(b)<<8)|((uint32_t)(c)<<16)|((uint32_t)(d)<<24))
#define ip_2_ip4(p) (p)
struct pbuf {struct pbuf *next;uint16_t tot_len,len;uint8_t *payload;};
struct tcp_pcb {ip_addr_t remote_ip;uint16_t local_port;void *arg;};
struct udp_pcb {uint16_t local_port;uint8_t tos;};
struct netif;
struct dhcp {unsigned state;};
#define DHCP_STATE_BACKING_OFF 7
struct dhcp *netif_dhcp_data(struct netif *n);
struct netif {ip4_addr_t ip,mask,gw;const char *hostname;};
#define netif_ip4_addr(n) (&(n)->ip)
#define netif_ip4_netmask(n) (&(n)->mask)
#define netif_ip4_gw(n) (&(n)->gw)
struct pbuf *pbuf_alloc(int layer,unsigned size,int type);
void pbuf_free(struct pbuf *p);
unsigned pbuf_copy_partial(const struct pbuf *p,void *out,unsigned n,unsigned offset);
void pbuf_take(struct pbuf *p,const void *in,unsigned n);
struct tcp_pcb *tcp_new_ip_type(int type);
err_t tcp_bind(struct tcp_pcb *p,const ip_addr_t *ip,unsigned port);
struct tcp_pcb *tcp_listen_with_backlog(struct tcp_pcb *p,unsigned count);
void tcp_accept(struct tcp_pcb *p,err_t(*cb)(void*,struct tcp_pcb*,err_t));
void tcp_arg(struct tcp_pcb *p,void *arg);
void tcp_recv(struct tcp_pcb *p,err_t(*cb)(void*,struct tcp_pcb*,struct pbuf*,err_t));
void tcp_err(struct tcp_pcb *p,void(*cb)(void*,err_t));
void tcp_abort(struct tcp_pcb *p);
err_t tcp_close(struct tcp_pcb *p);
void tcp_nagle_disable(struct tcp_pcb *p);
unsigned tcp_sndbuf(struct tcp_pcb *p);
err_t tcp_write(struct tcp_pcb *p,const void *data,unsigned n,unsigned flags);
err_t tcp_output(struct tcp_pcb *p);
void tcp_recved(struct tcp_pcb *p,unsigned n);
struct udp_pcb *udp_new_ip_type(int type);
err_t udp_bind(struct udp_pcb *p,const ip_addr_t *ip,unsigned port);
void udp_remove(struct udp_pcb *p);
void udp_recv(struct udp_pcb *p,void(*cb)(void*,struct udp_pcb*,struct pbuf*,const ip_addr_t*,u16_t),void *arg);
err_t udp_sendto(struct udp_pcb *p,struct pbuf *buffer,const ip_addr_t *ip,unsigned port);
void ip_set_option(struct udp_pcb *p,unsigned option);
bool dhcp_supplied_address(struct netif *n);
const ip_addr_t *dns_getserver(unsigned n);
#endif
