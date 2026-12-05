/* Calls the production CDC dispatcher/transaction owner. Hardware is replaced. */
#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "../config/uab_config_service.c"
#include "../config/uab_wifi_config.c"
#include "../protocol/uab_provision_frame.c"
static unsigned checks,saves,configures,reboots;
static uint64_t fake_us=1000000;
static bool live=true,save_ok=true,readonly,jumper;
static uint8_t output[4116];static unsigned output_size;
static uab_net_link_t fake_link={.stage="UNCONFIGURED",.error="OK"};
#define CHECK(x) do{checks++;assert(x);}while(0)
bool gpio_get(unsigned gpio){CHECK(gpio==2);return !jumper;}
uint64_t time_us_64(void){return fake_us;}uint32_t time_us_32(void){return (uint32_t)fake_us;}
uint32_t get_rand_32(void){return ++checks;}uint64_t get_rand_64(void){return ++checks;}
void watchdog_reboot(uint32_t a,uint32_t b,uint32_t ms){(void)a;(void)b;(void)ms;reboots++;}
bool usb_runtime_maintenance(void){return true;}
bool usb_runtime_pause_for_flash(void){return true;}
void usb_runtime_resume_after_flash(void){}
bool usb_cdc_config_tx_idle(void){return true;}
bool usb_cdc_config_connected(void){return live;}
unsigned usb_cdc_config_read(uint8_t*out,unsigned n){(void)out;(void)n;return 0;}
bool usb_cdc_config_write(const uint8_t*data,unsigned n){memcpy(output,data,n);output_size=n;return true;}
bool uab_config_read_only(void){return readonly;}
uint32_t uab_board_flash_jedec_id(void){return 0x204018;}
bool uab_config_save(const uab_config_t*c){(void)c;saves++;return save_ok;}
bool uab_config_finish_forget(uab_config_t*c){if(save_ok){c->forget_pending=false;c->revision++;return true;}return false;}
void uab_net_shutdown(void){fake_link.ready=false;}
bool uab_net_configure(const uab_wifi_config_t*c){(void)c;configures++;fake_link.ready=false;return true;}
const uab_net_link_t *uab_net_link_snapshot(void){return &fake_link;}
const char *uab_wifi_scan_start(void){return NULL;}
unsigned uab_wifi_scan_results(unsigned cursor,uab_wifi_scan_result_t*out,unsigned cap,bool*done){(void)cursor;(void)out;(void)cap;*done=true;return 0;}
static uint32_t id;
static cJSON *call(uab_config_t*c,const char*payload,uint32_t request_id,bool network_busy){
    unsigned n=(unsigned)strlen(payload);uabp_encode(parser.data,sizeof(parser.data),1,request_id,payload,n);request(c,network_busy,false);
    CHECK(output_size>=20&&uab_crc32(output,output_size-4)==uabp_get32(output+output_size-4));
    output[output_size-4]=0;cJSON *reply=cJSON_Parse((char*)output+16);CHECK(reply);return reply;
}
static void code(cJSON*r,const char*expected){CHECK(!strcmp(str(r,"code"),expected));cJSON_Delete(r);}
static const char *prepare="{\"op\":\"PREPARE_NETWORK_CONFIG\",\"boot_id\":\"42\",\"base_revision\":\"1\",\"candidate\":{\"transport\":\"wifi\",\"ssid\":\"Lab24G\",\"password\":\"FAKEsecret123\",\"security\":\"wpa2_psk\",\"country\":\"CN\",\"ipv4\":{\"mode\":\"dhcp\"}}}";
int main(void){
    uab_config_t committed={.revision=1,.product="Board",.manufacturer="Test",.playback="Audio"};uab_config_service_init(&committed,42,"0011");
    cJSON *hello=call(&committed,"{\"op\":\"HELLO\"}",++id,false);
    CHECK(!strcmp(str(cJSON_GetObjectItemCaseSensitive(hello,"data"),"flash_jedec_id"),"204018"));
    code(hello,"OK");
    code(call(&committed,prepare,++id,true),"BUSY");CHECK(!pending&&!saves);
    code(call(&committed,"{\"op\":\"FORGET_WIFI\",\"boot_id\":\"old\"}",++id,false),"BOOT_MISMATCH");
    code(call(&committed,"{\"op\":\"HELLO\",\"op\":\"FORGET_WIFI\"}",++id,false),"INVALID_FRAME");
    code(call(&committed,prepare,++id,false),"OK");CHECK(pending&&!applied&&!saves);CHECK(!strstr((char*)output+16,"FAKEsecret"));
    uint32_t prepared_id=id;char tid[33];strcpy(tid,transaction);code(call(&committed,prepare,prepared_id,false),"OK");CHECK(!strcmp(tid,transaction));
    code(call(&committed,"{\"op\":\"HELLO\"}",prepared_id,false),"ID_CONFLICT");
    char command[256];snprintf(command,sizeof(command),"{\"op\":\"APPLY_NETWORK_CONFIG\",\"boot_id\":\"42\",\"transaction_id\":\"%s\"}",tid);
    code(call(&committed,command,++id,false),"OK");CHECK(applied&&!saves);fake_link.ready=true;uab_config_service_poll(&committed,false,false);CHECK(!strcmp(last_stage,"WAIT_CONFIRM"));
    snprintf(command,sizeof(command),"{\"op\":\"CONFIRM_NETWORK_CONFIG\",\"boot_id\":\"42\",\"transaction_id\":\"%s\"}",tid);
    code(call(&committed,command,++id,false),"OK");uint32_t confirm_id=id;CHECK(save_pending&&!saves);fake_us+=200000;live=false;uab_config_service_poll(&committed,false,false);
    CHECK(saves==1&&committed.revision==2&&!strcmp(committed.last_transaction_id,tid)&&!pending);
    code(call(&committed,command,confirm_id,false),"OK");CHECK(saves==1);
    code(call(&committed,"{\"op\":\"GET_NETWORK_CONFIG\",\"boot_id\":\"42\"}",++id,false),"OK");CHECK(!strstr((char*)output+16,"FAKEsecret"));
    for(unsigned poll=0;poll<100;poll++)code(call(&committed,"{\"op\":\"GET_OPERATION\",\"boot_id\":\"42\"}",++id,false),"OK");
    jumper=true;code(call(&committed,"{\"op\":\"EXIT_MAINTENANCE\",\"boot_id\":\"42\"}",++id,false),"REMOVE_MAINTENANCE_JUMPER");CHECK(!exit_at);jumper=false;
    /* New transaction times out and clears every byte of the RAM candidate. */
    committed.revision=1;fake_us+=61000000;live=true;code(call(&committed,prepare,++id,false),"OK");fake_us+=121000000;uab_config_service_poll(&committed,false,false);CHECK(!pending&&!strcmp(last_stage,"ROLLED_BACK"));
    for(unsigned i=0;i<sizeof(candidate);i++)CHECK(!((uint8_t*)&candidate)[i]);
    readonly=true;code(call(&committed,prepare,++id,false),"NOT_SUPPORTED");readonly=false;
    fake_us+=61000000;code(call(&committed,prepare,++id,false),"OK");live=true;uab_config_service_poll(&committed,false,false);live=false;uab_config_service_poll(&committed,false,false);CHECK(!pending&&!strcmp(last_error,"USB_DISCONNECTED"));
    fake_us+=61000000;live=true;
    code(call(&committed,"{\"op\":\"FORGET_WIFI\",\"boot_id\":\"42\",\"base_revision\":\"1\",\"confirm\":true}",++id,false),"OK");fake_us+=200000;uab_config_service_poll(&committed,false,false);CHECK(!committed.wifi.ssid_len&&!committed.wifi.password_len&&!committed.forget_pending&&!forget_pending);
    // Remote control must survive a network change and commit only after DHCP.
    cJSON *args=cJSON_Parse("{\"ssid_hex\":\"416263\",\"open\":false,\"follow\":true}");
    cJSON *data=NULL;unsigned before_save=saves;
    CHECK(!strcmp(uab_wifi_control(&committed,"WIFI_JOIN",args,false,&data),"PASSWORD_REQUIRED"));
    CHECK(saves==before_save&&!remote_join);
    cJSON_ReplaceItemInObject(args,"open",cJSON_CreateTrue());
    CHECK(!uab_wifi_control(&committed,"WIFI_JOIN",args,false,&data)&&remote_join);
    CHECK(!strcmp(uab_wifi_control(&committed,"WIFI_SCAN_START",args,false,&data),"BUSY"));
    fake_us+=600000;uab_wifi_control_poll(&committed);CHECK(remote_join&&!fake_link.ready&&!committed.wifi.ssid_len);
    fake_link.ready=true;uab_wifi_control_poll(&committed);CHECK(!remote_join&&saves==before_save+1&&committed.wifi.ssid_len==3);
    cJSON_Delete(args);
    args=cJSON_Parse("{\"enabled\":false}");CHECK(!uab_wifi_control(&committed,"WIFI_SET_AUTO",args,false,&data)&&committed.follow_pc_disabled);
    cJSON_Delete(args);
    args=cJSON_Parse("{\"follow\":true,\"open\":true,\"ssid_hex\":\"414244\"}");
    CHECK(!strcmp(uab_wifi_control(&committed,"WIFI_JOIN",args,false,&data),"AUTO_DISABLED"));
    committed.follow_pc_disabled=false;
    committed.previous_wifi[0]=(uab_wifi_config_t){.ssid_len=3,.ssid={'A','B','D'},.security=1,.password_len=8,.country="US"};
    memcpy(committed.previous_wifi[0].password,"fixture1",8);
    CHECK(!strcmp(uab_wifi_control(&committed,"WIFI_JOIN",args,false,&data),"SECURITY_MISMATCH"));
    cJSON_ReplaceItemInObject(args,"open",cJSON_CreateFalse());
    CHECK(!uab_wifi_control(&committed,"WIFI_JOIN",args,false,&data));
    fake_us+=600000;uab_wifi_control_poll(&committed);fake_link.error="AUTH_FAILED";uab_wifi_control_poll(&committed);
    CHECK(!remote_join&&!strcmp(remote_stage,"ROLLED_BACK")&&committed.wifi.ssid[1]=='b');
    fake_link.error="OK";CHECK(!uab_wifi_control(&committed,"WIFI_JOIN",args,false,&data));
    fake_us+=600000;uab_wifi_control_poll(&committed);fake_link.ready=true;uab_wifi_control_poll(&committed);
    CHECK(committed.wifi.ssid[1]=='B'&&committed.wifi.security&&committed.previous_wifi[0].ssid[1]=='b');
    CHECK(!uab_wifi_control(&committed,"WIFI_STATUS",args,false,&data));char *status=cJSON_PrintUnformatted(data);
    CHECK(!strstr(status,"fixture1"));cJSON_free(status);cJSON_Delete(data);cJSON_Delete(args);
    printf("PASS: %u production CDC transaction/boot/cache/rollback/secret/forget checks\n",checks);return 0;
}
