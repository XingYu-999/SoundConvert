#include "fake_lwip.h"
#define CYW43_ITF_STA 0
#define CYW43_COUNTRY(a,b,r) ((a)|((b)<<8)|((r)<<16))
#define CYW43_NO_POWERSAVE_MODE 0
#define CYW43_DEFAULT_PM 1
#define CYW43_WL_GPIO_LED_PIN 0
#define CYW43_AUTH_OPEN 0
#define CYW43_AUTH_WPA2_AES_PSK 1
#define CYW43_CHANNEL_NONE 0xffffffffu
#define CYW43_LINK_DOWN 0
#define CYW43_LINK_JOIN 1
#define CYW43_LINK_NOIP 2
#define CYW43_LINK_UP 3
#define CYW43_LINK_FAIL -1
#define CYW43_LINK_NONET -2
#define CYW43_LINK_BADAUTH -3
typedef struct {struct netif netif[1];} cyw43_t;
typedef struct {uint8_t ssid_len,ssid[32],bssid[6];int16_t rssi;uint8_t channel;uint32_t auth_mode;} cyw43_ev_scan_result_t;
typedef struct {unsigned unused;} cyw43_wifi_scan_options_t;
extern cyw43_t cyw43_state;
int cyw43_arch_init_with_country(uint32_t country);
void cyw43_arch_enable_sta_mode(void);
void cyw43_arch_disable_sta_mode(void);
void cyw43_wifi_set_up(cyw43_t *s,int itf,bool up,uint32_t country);
void cyw43_arch_deinit(void);
void cyw43_arch_poll(void);
int cyw43_wifi_pm(cyw43_t *s,unsigned mode);
static inline int cyw43_wifi_get_rssi(cyw43_t *s,int32_t *value){(void)s;*value=-50;return 0;}
int cyw43_gpio_set(cyw43_t *s,int gpio,bool value);
int cyw43_wifi_get_mac(cyw43_t *s,unsigned itf,uint8_t mac[6]);
int cyw43_wifi_leave(cyw43_t *s,unsigned itf);
int cyw43_tcpip_link_status(cyw43_t *s,unsigned itf);
int cyw43_wifi_join(cyw43_t *s,size_t n,const uint8_t *ssid,size_t key_n,const uint8_t *key,uint32_t auth,const uint8_t *bssid,uint32_t channel);
bool cyw43_wifi_scan_active(cyw43_t *s);
int cyw43_wifi_scan(cyw43_t *s,cyw43_wifi_scan_options_t *o,void *arg,int(*cb)(void*,const cyw43_ev_scan_result_t*));
uint64_t time_us_64(void);
uint32_t time_us_32(void);
