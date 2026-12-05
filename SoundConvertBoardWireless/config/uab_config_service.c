#include "uab_config_service.h"
#include "protocol/uab_provision_frame.h"
#include "net/uab_net.h"
#include "usb/usb_runtime.h"
#include "usb/usb_cdc_config.h"
#include "uab_crypto.h"
#include "board/board_config.h"
#include "pico/stdlib.h"
#include "pico/rand.h"
#include "hardware/watchdog.h"
#include "cJSON.h"
#include <string.h>
#include <stdio.h>
#include <inttypes.h>
static uabp_parser_t parser;
static uint8_t wire[UABP_FRAME_MAX];
static char json[4097],boot[24],device[33];
static uint64_t boot_id,deadline,save_at,exit_at,save_deadline;
static bool remote_join;
static uint64_t join_at;
static bool pending,applied,save_pending,forget_pending,was_connected;
static char transaction[33],last_stage[24]="IDLE";
static uab_config_t candidate;
static const char *last_error="OK";
typedef struct { uint32_t id;uint8_t digest[32];uint64_t expires;uint16_t size;char reply[1024]; } cache_t;
static cache_t cache[8];
static uint64_t ms(void){return time_us_64()/1000;}
static const char *str(cJSON *o,const char *key){cJSON *v=cJSON_GetObjectItemCaseSensitive(o,key);return cJSON_IsString(v)?v->valuestring:NULL;}
static void text(cJSON *o,const char *key,const char *value){cJSON_AddStringToObject(o,key,value);}
static void u64(cJSON *o,const char *key,uint64_t value){char s[24];snprintf(s,sizeof(s),"%" PRIu64,value);text(o,key,s);}
static bool parse_u64(const char *s,uint64_t *v){if(!s||!*s)return false;uint64_t n=0;for(;*s;s++){unsigned d=(unsigned)(*s-'0');if(d>9||n>(UINT64_MAX-d)/10)return false;n=n*10+d;}*v=n;return true;}
static bool schema(cJSON *o,const char *keys){
    for(cJSON *c=o->child;c;c=c->next){char key[80];if(!c->string||strlen(c->string)>70)return false;snprintf(key,sizeof(key),"|%s|",c->string);if(!strstr(keys,key))return false;}return true;
}
static bool valid_tree(cJSON *o,unsigned depth){if(depth>12)return false;unsigned count=0;for(cJSON *c=o->child;c;c=c->next){if(++count>128)return false;for(cJSON *p=o->child;p!=c;p=p->next)if(c->string&&p->string&&!strcmp(c->string,p->string))return false;if(!valid_tree(c,depth+1))return false;}return true;}
static bool utf8(const uint8_t *s,unsigned n){
    for(unsigned i=0;i<n;){uint32_t c=s[i++];if(!c)return false;if(c<128)continue;unsigned need;uint32_t min;
        if(c>=0xc2&&c<=0xdf){need=1;min=0x80;c&=31;}else if(c>=0xe0&&c<=0xef){need=2;min=0x800;c&=15;}else if(c>=0xf0&&c<=0xf4){need=3;min=0x10000;c&=7;}else return false;
        if(i+need>n)return false;while(need--){if((s[i]&0xc0)!=0x80)return false;c=(c<<6)|(s[i++]&63);}if(c<min||c>0x10ffff||(c>=0xd800&&c<=0xdfff))return false;
    }return true;
}
static bool hex_decode(const char *s,uint8_t *out,unsigned cap,unsigned *count){
    if(!s||strlen(s)%2||strlen(s)>cap*2)return false;unsigned n=(unsigned)strlen(s)/2;
    for(unsigned i=0;i<n;i++){unsigned value=0;for(unsigned j=0;j<2;j++){char c=s[i*2+j];unsigned v=c>='0'&&c<='9'?c-'0':c>='a'&&c<='f'?c-'a'+10:c>='A'&&c<='F'?c-'A'+10:99;if(v>15)return false;value=value*16+v;}out[i]=value;}*count=n;return true;
}
static void hex_encode(const uint8_t *s,unsigned n,char *out){static const char h[]="0123456789abcdef";for(unsigned i=0;i<n;i++){out[i*2]=h[s[i]>>4];out[i*2+1]=h[s[i]&15];}out[n*2]=0;}
static const char *parse_candidate(cJSON *o,uab_config_t *out,const uab_config_t *committed){
    if(!cJSON_IsObject(o)||!schema(o,"|transport||ssid||ssid_hex||security||password||psk_hex||country||bssid||ipv4|"))return "INVALID_CONFIG";
    const char *transport=str(o,"transport"),*ssid=str(o,"ssid"),*ssid_hex=str(o,"ssid_hex"),*security=str(o,"security"),*password=str(o,"password"),*psk=str(o,"psk_hex"),*country=str(o,"country");
    if(!transport||strcmp(transport,"wifi")||(!ssid&&!ssid_hex)||(ssid&&ssid_hex)||!security||!country||strlen(country)!=2)return "INVALID_CONFIG";
    const char *optional[]={"ssid","ssid_hex","password","psk_hex","bssid"};
    for(unsigned i=0;i<5;i++){cJSON *v=cJSON_GetObjectItemCaseSensitive(o,optional[i]);if(v&&!cJSON_IsString(v))return "INVALID_CONFIG";}
    *out=*committed;uab_secure_zero(&out->wifi,sizeof(out->wifi));memcpy(out->wifi.country,country,2);
    unsigned n;if(ssid){n=(unsigned)strlen(ssid);if(n>32)return "INVALID_CONFIG";memcpy(out->wifi.ssid,ssid,n);}else if(!hex_decode(ssid_hex,out->wifi.ssid,32,&n))return "INVALID_CONFIG";out->wifi.ssid_len=n;
    if(!strcmp(security,"open"))out->wifi.security=0;else if(!strcmp(security,"wpa2_psk"))out->wifi.security=1;else return "UNSUPPORTED_SECURITY";
    if(password&&psk)return "INVALID_CONFIG";const char *key=psk?psk:password;out->wifi.credential_type=psk?1:0;
    if(key){n=(unsigned)strlen(key);if(n>64)return "INVALID_CONFIG";memcpy(out->wifi.password,key,n);out->wifi.password_len=n;}
    const char *bssid=str(o,"bssid");if(bssid){if(!hex_decode(bssid,out->wifi.bssid,6,&n)||n!=6)return "INVALID_CONFIG";out->wifi.bssid_set=true;}
    cJSON *ip=cJSON_GetObjectItemCaseSensitive(o,"ipv4");const char *mode=str(ip,"mode");
    if(!cJSON_IsObject(ip)||!schema(ip,"|mode|")||!mode)return "INVALID_CONFIG";if(strcmp(mode,"dhcp"))return "NOT_SUPPORTED";out->mode=0;
    return uab_wifi_config_validate(&out->wifi,false);
}
static cJSON *config_json(const uab_config_t *c){
    cJSON *o=cJSON_CreateObject();char hex[65];hex_encode(c->wifi.ssid,c->wifi.ssid_len,hex);text(o,"ssid_hex",hex);
    if(utf8(c->wifi.ssid,c->wifi.ssid_len)){char ssid[33];memcpy(ssid,c->wifi.ssid,c->wifi.ssid_len);ssid[c->wifi.ssid_len]=0;text(o,"ssid",ssid);}
    text(o,"transport","wifi");text(o,"security",c->wifi.security?"wpa2_psk":"open");text(o,"country",c->wifi.country);cJSON_AddBoolToObject(o,"password_set",c->wifi.password_len!=0);u64(o,"revision",c->revision);
    text(o,"last_transaction_id",c->last_transaction_id);cJSON_AddBoolToObject(o,"read_only",uab_config_read_only());cJSON_AddBoolToObject(o,"forget_pending",c->forget_pending);return o;
}
static cJSON *operation(const uab_config_t *c){
    cJSON *o=cJSON_CreateObject();const uab_net_link_t *l=uab_net_link_snapshot();text(o,"stage",last_stage);text(o,"transaction_id",transaction);text(o,"network_stage",l->stage);text(o,"error",strcmp(last_error,"OK")?last_error:l->error);
    char ip[20];snprintf(ip,sizeof(ip),"%u.%u.%u.%u",l->address.ip[0],l->address.ip[1],l->address.ip[2],l->address.ip[3]);text(o,"ip",ip);cJSON_AddBoolToObject(o,"ready",l->ready);u64(o,"remaining_ms",deadline>ms()?deadline-ms():0);u64(o,"revision",c->revision);text(o,"last_transaction_id",c->last_transaction_id);return o;
}
bool uab_config_service_busy(void){return remote_join||pending||save_pending||forget_pending;}
bool uab_config_service_save(const uab_config_t *c){
    if(!usb_runtime_pause_for_flash())return false;
    bool ok=uab_config_save(c);usb_runtime_resume_after_flash();return ok;
}
static void rollback(const uab_config_t *committed,const char *reason){
    if(applied)uab_net_configure(&committed->wifi);pending=applied=false;uab_secure_zero(&candidate,sizeof(candidate));strcpy(last_stage,"ROLLED_BACK");last_error=reason;deadline=0;
}
void uab_config_service_init(uab_config_t *committed,uint64_t id,const char *device_id){
    boot_id=id;snprintf(boot,sizeof(boot),"%" PRIu64,id);snprintf(device,sizeof(device),"%s",device_id);
    /* Resume interrupted secure deletion before permitting normal USB boot. */
    if(committed->forget_pending){forget_pending=true;save_at=ms()+1000;strcpy(last_stage,"FORGET_PENDING");}
}
static bool respond(uint32_t id,const char *payload,unsigned n){size_t size=uabp_encode(wire,sizeof(wire),2,id,payload,n);return size&&usb_cdc_config_write(wire,(unsigned)size);}
static const char *scan_page(cJSON *root,cJSON **result){
    const char *error=NULL;cJSON *data=NULL;
            cJSON *v=cJSON_GetObjectItemCaseSensitive(root,"cursor");int cursor=v?v->valueint:0;if((v&&(!cJSON_IsNumber(v)||v->valuedouble!=cursor))||cursor<0||cursor>32)error="INVALID_CONFIG";
            else{uab_wifi_scan_result_t results[4];bool done;unsigned count=uab_wifi_scan_results(cursor,results,4,&done);data=cJSON_CreateObject();cJSON *items=cJSON_AddArrayToObject(data,"items");for(unsigned i=0;i<count;i++){cJSON *r=cJSON_CreateObject();char hex[65];hex_encode(results[i].ssid,results[i].ssid_len,hex);text(r,"ssid_hex",hex);hex_encode(results[i].bssid,6,hex);text(r,"bssid",hex);cJSON_AddNumberToObject(r,"rssi",results[i].rssi);cJSON_AddNumberToObject(r,"channel",results[i].channel);cJSON_AddNumberToObject(r,"auth",results[i].auth);cJSON_AddItemToArray(items,r);}cJSON_AddNumberToObject(data,"next_cursor",cursor+count);cJSON_AddBoolToObject(data,"done",done);}
    *result=data;return error;
}

static bool same_ssid(const uab_wifi_config_t *wifi,const uint8_t *ssid,unsigned size){
    return size && wifi->ssid_len==size && !memcmp(wifi->ssid,ssid,size);
}
static const char *remote_stage="IDLE";
static const char *remote_error="OK";
const char *uab_wifi_control(uab_config_t *committed,const char *op,cJSON *args,bool busy,cJSON **data){
    if(!strcmp(op,"WIFI_STATUS")){
        *data=config_json(committed);
        const uab_net_link_t *link=uab_net_link_snapshot();
        cJSON_AddBoolToObject(*data,"auto_follow",!committed->follow_pc_disabled);
        cJSON_AddBoolToObject(*data,"ready",link->ready);
        text(*data,"stage",remote_join?(join_at?"APPLYING":link->stage):remote_stage);
        text(*data,"network_stage",link->stage);
        text(*data,"error",strcmp(remote_error,"OK")?remote_error:link->error);
        char ip[16];snprintf(ip,sizeof(ip),"%u.%u.%u.%u",link->address.ip[0],link->address.ip[1],link->address.ip[2],link->address.ip[3]);text(*data,"ip",ip);
        return NULL;
    }
    if(!strcmp(op,"WIFI_SCAN_RESULTS"))return scan_page(args,data);
    if(uab_config_service_busy()||busy)return "BUSY";
    if(!strcmp(op,"WIFI_SCAN_START"))return uab_wifi_scan_start();
    if(uab_config_read_only())return "STORAGE_READ_ONLY";
    if(!strcmp(op,"WIFI_SET_AUTO")){
        cJSON *value=cJSON_GetObjectItemCaseSensitive(args,"enabled");
        if(!cJSON_IsBool(value))return "INVALID_CONFIG";
        bool disabled=cJSON_IsFalse(value);
        if(disabled!=committed->follow_pc_disabled){
            candidate=*committed;candidate.follow_pc_disabled=disabled;candidate.revision++;
            bool saved=uab_config_service_save(&candidate);
            if(saved)*committed=candidate;
            uab_secure_zero(&candidate,sizeof(candidate));
            if(!saved)return "STORAGE_ERROR";
        }
        return NULL;
    }
    if(strcmp(op,"WIFI_JOIN"))return "NOT_SUPPORTED";
    const char *error;
    if(cJSON_IsTrue(cJSON_GetObjectItemCaseSensitive(args,"follow"))){
        if(committed->follow_pc_disabled)return "AUTO_DISABLED";
        uint8_t ssid[32];unsigned len;
        if(!hex_decode(str(args,"ssid_hex"),ssid,sizeof(ssid),&len)||!len)return "INVALID_CONFIG";
        cJSON *open=cJSON_GetObjectItemCaseSensitive(args,"open");
        if(!cJSON_IsBool(open))return "INVALID_CONFIG";
        const uab_wifi_config_t *found=NULL;
        if(same_ssid(&committed->wifi,ssid,len))found=&committed->wifi;
        for(unsigned i=0;!found && i<3;i++)if(same_ssid(&committed->previous_wifi[i],ssid,len))found=&committed->previous_wifi[i];
        if(found && (found->security==0)!=cJSON_IsTrue(open))return "SECURITY_MISMATCH";
        if(!found && !cJSON_IsTrue(open))return "PASSWORD_REQUIRED";
        if(found==&committed->wifi)return NULL;
        candidate=*committed;
        if(found)candidate.wifi=*found;
        else{
            memset(&candidate.wifi,0,sizeof(candidate.wifi));
            memcpy(candidate.wifi.ssid,ssid,len);candidate.wifi.ssid_len=len;
            memcpy(candidate.wifi.country,committed->wifi.country[0]?committed->wifi.country:"XX",2);
        }
    }else{
        error=parse_candidate(cJSON_GetObjectItemCaseSensitive(args,"candidate"),&candidate,committed);
        if(error){uab_secure_zero(&candidate,sizeof(candidate));return error;}
        if(cJSON_IsTrue(cJSON_GetObjectItemCaseSensitive(args,"pause_follow")))candidate.follow_pc_disabled=true;
    }
    memset(candidate.previous_wifi,0,sizeof(candidate.previous_wifi));
    unsigned count=0;
    for(unsigned i=0;i<4 && count<3;i++){
        const uab_wifi_config_t *old=i?&committed->previous_wifi[i-1]:&committed->wifi;
        if(old->ssid_len && !same_ssid(old,candidate.wifi.ssid,candidate.wifi.ssid_len))candidate.previous_wifi[count++]=*old;
    }
    remote_join=true;remote_stage="APPLYING";remote_error="OK";join_at=ms()+500;deadline=ms()+60000;
    return NULL;
}
void uab_wifi_control_poll(uab_config_t *committed){
    if(!remote_join)return;
    if(join_at){
        if(ms()<join_at)return;
        join_at=0;
        if(uab_net_configure(&candidate.wifi))return;
        remote_error="DRIVER_FAULT";
    }else{
        const uab_net_link_t *link=uab_net_link_snapshot();
        if(link->ready){
            candidate.revision=committed->revision+1;
            if(uab_config_service_save(&candidate)){
                *committed=candidate;remote_stage="COMMITTED";remote_error="OK";
                // A blank board booted into CDC. Restore its normal audio profile.
                if(usb_runtime_maintenance() && gpio_get(UAB_MAINTENANCE_GPIO))exit_at=ms()+2000;
            }else remote_error="FLASH_VERIFY_FAILED";
        }else if(ms()>=deadline || !strcmp(link->error,"AUTH_FAILED") || !strcmp(link->error,"AP_NOT_FOUND")){
            remote_error=strcmp(link->error,"OK")?link->error:"JOIN_TIMEOUT";
        }else return;
    }
    if(strcmp(remote_error,"OK")){remote_stage="ROLLED_BACK";uab_net_configure(&committed->wifi);}
    remote_join=false;deadline=0;uab_secure_zero(&candidate,sizeof(candidate));
}
static void request(uab_config_t *committed,bool network_transaction,bool streaming){
    unsigned n=uabp_get32(parser.data+12);uint32_t id=uabp_get32(parser.data+8);uint8_t digest[32];uab_sha256(parser.data+16,n,digest);
    int slot=-1;for(unsigned i=0;i<8;i++){
        if(cache[i].expires<=ms()){if(slot<0)slot=i;continue;}
        if(cache[i].id==id){
            if(!uab_equal(cache[i].digest,digest,32)){const char *error="{\"ok\":false,\"code\":\"ID_CONFLICT\"}";respond(id,error,(unsigned)strlen(error));}
            else if(cache[i].size)respond(id,cache[i].reply,cache[i].size);
            else{const char *error="{\"ok\":false,\"code\":\"RESULT_UNKNOWN\"}";respond(id,error,(unsigned)strlen(error));}
            uab_secure_zero(parser.data,sizeof(parser.data));return;
        }
    }
    const char *error=NULL; cJSON *data=NULL;

    if(!utf8(parser.data+16,n))error="INVALID_FRAME";
    /* cJSON otherwise accepts escaped NUL, hiding suffixes in keys/password. */
    for(unsigned i=16;i+5<16+n;i++)if(parser.data[i]=='\\'){if(parser.data[i+1]=='u'&&!memcmp(parser.data+i+2,"0000",4))error="INVALID_FRAME";i++;}
    parser.data[16+n]=0;cJSON *root=error?NULL:cJSON_ParseWithLengthOpts((char*)parser.data+16,n+1,NULL,1);
    const char *op=str(root,"op"),*request_boot=str(root,"boot_id");
    if(!error&&(!cJSON_IsObject(root)||!valid_tree(root,0)||!op||!schema(root,"|op||boot_id||candidate||base_revision||transaction_id||cursor||confirm|")))error="INVALID_FRAME";
    if(!error&&strcmp(op,"HELLO")&&(!request_boot||strcmp(request_boot,boot)))error="BOOT_MISMATCH";
    bool mutation=op&&strcmp(op,"HELLO")&&strcmp(op,"GET_NETWORK_CONFIG")&&strcmp(op,"GET_OPERATION")&&strcmp(op,"WIFI_SCAN_RESULTS")&&strcmp(op,"VALIDATE_NETWORK_CONFIG");
    if(!error&&mutation&&remote_join)error="BUSY";
    if(!error&&mutation&&slot<0)error="BUSY";
    if(!error){
        if(!strcmp(op,"HELLO")){
            char flash_id[7];
            snprintf(flash_id,sizeof(flash_id),"%06" PRIX32,uab_board_flash_jedec_id());
            data=cJSON_CreateObject();
            text(data,"boot_id",boot);
            text(data,"device_id",device);
            text(data,"board_model",UAB_BOARD_MODEL);
            text(data,"firmware_version",UAB_FIRMWARE_VERSION);
            text(data,"flash_jedec_id",flash_id);
            cJSON_AddNumberToObject(data,"protocol",1);
            cJSON_AddBoolToObject(data,"static_ipv4_supported",false);
            cJSON_AddBoolToObject(data,"wifi_supported",true);
        }
        else if(!strcmp(op,"GET_NETWORK_CONFIG"))data=config_json(committed);
        else if(!strcmp(op,"GET_OPERATION"))data=operation(committed);
        else if(!strcmp(op,"WIFI_SCAN_START")){if(streaming||pending||save_pending||network_transaction)error="BUSY";else{error=uab_wifi_scan_start();if(!error){data=cJSON_CreateObject();text(data,"operation_id","wifi-scan");}}}
        else if(!strcmp(op,"WIFI_SCAN_RESULTS")){
            error=scan_page(root,&data);
        }
        else if(!strcmp(op,"VALIDATE_NETWORK_CONFIG")||!strcmp(op,"PREPARE_NETWORK_CONFIG")){
            uint64_t revision=0;
            if(uab_config_read_only())error="NOT_SUPPORTED";
            else if(network_transaction||uab_config_service_busy())error="BUSY";
            else if(!parse_u64(str(root,"base_revision"),&revision)||revision!=committed->revision)error="REVISION_CONFLICT";
            else if(!(error=parse_candidate(cJSON_GetObjectItemCaseSensitive(root,"candidate"),&candidate,committed))){
                if(!strcmp(op,"PREPARE_NETWORK_CONFIG")){pending=true;applied=false;last_error="OK";deadline=ms()+120000;snprintf(transaction,sizeof(transaction),"%016" PRIx64 "%016" PRIx64,get_rand_64(),get_rand_64());strcpy(last_stage,"PREPARED");data=operation(committed);}else{data=cJSON_CreateObject();cJSON_AddBoolToObject(data,"valid",true);uab_secure_zero(&candidate,sizeof(candidate));}
            } else uab_secure_zero(&candidate,sizeof(candidate));
        }
        else if(!strcmp(op,"APPLY_NETWORK_CONFIG")||!strcmp(op,"CONFIRM_NETWORK_CONFIG")||!strcmp(op,"ROLLBACK_NETWORK_CONFIG")){
            const char *tid=str(root,"transaction_id");
            if(!pending||!tid||strcmp(tid,transaction))error="TRANSACTION_NOT_FOUND";
            else if(ms()>deadline){rollback(committed,"TRANSACTION_EXPIRED");error="TRANSACTION_EXPIRED";}
            else if(!strcmp(op,"ROLLBACK_NETWORK_CONFIG")){rollback(committed,"OK");data=operation(committed);}
            else if(!strcmp(op,"APPLY_NETWORK_CONFIG")){if(applied)error="BUSY";else{applied=true;deadline=ms()+120000;strcpy(last_stage,"APPLYING");if(!uab_net_configure(&candidate.wifi))last_error="DRIVER_FAULT";data=operation(committed);}}
            else if(strcmp(last_stage,"WAIT_CONFIRM")||!uab_net_link_snapshot()->ready)error="NETWORK_NOT_READY";
            else{save_pending=true;save_at=ms()+100;save_deadline=ms()+10000;strcpy(last_stage,"COMMIT_PENDING");data=operation(committed);}
        }
        else if(!strcmp(op,"FORGET_WIFI")){
            uint64_t revision=0;
            if(!cJSON_IsTrue(cJSON_GetObjectItemCaseSensitive(root,"confirm")))error="INVALID_CONFIG";
            else if(pending||network_transaction||save_pending||forget_pending)error="BUSY";
            else if(!parse_u64(str(root,"base_revision"),&revision)||revision!=committed->revision)error="REVISION_CONFLICT";
            else if(uab_config_read_only())error="NOT_SUPPORTED";
            else{candidate=*committed;uab_secure_zero(&candidate.wifi,sizeof(candidate.wifi));uab_secure_zero(candidate.previous_wifi,sizeof(candidate.previous_wifi));candidate.forget_pending=true;candidate.revision++;snprintf(candidate.last_transaction_id,sizeof(candidate.last_transaction_id),"forget-%016" PRIx64,get_rand_64());save_pending=true;forget_pending=true;save_at=ms()+100;save_deadline=ms()+10000;strcpy(last_stage,"COMMIT_PENDING");data=operation(committed);}
        }
        else if(!strcmp(op,"EXIT_MAINTENANCE")){
            if(pending||save_pending||forget_pending||!committed->wifi.ssid_len||uab_config_read_only())error="INVALID_CONFIG";
            else if(!gpio_get(UAB_MAINTENANCE_GPIO))error="REMOVE_MAINTENANCE_JUMPER";
            else{exit_at=ms()+100;data=cJSON_CreateObject();cJSON_AddBoolToObject(data,"reboot_required",true);}
        }else error="NOT_SUPPORTED";
    }
    cJSON *reply=cJSON_CreateObject();cJSON_AddBoolToObject(reply,"ok",!error);text(reply,"code",error?error:"OK");text(reply,"boot_id",boot);if(data)cJSON_AddItemToObject(reply,"data",data);
    if(!cJSON_PrintPreallocated(reply,json,sizeof(json),false)){strcpy(json,"{\"ok\":false,\"code\":\"BUSY\"}");}
    unsigned size=(unsigned)strlen(json);respond(id,json,size);
    if(slot>=0&&mutation){cache[slot].id=id;cache[slot].expires=ms()+60000;memcpy(cache[slot].digest,digest,32);cache[slot].size=size<sizeof(cache[slot].reply)?size:0;if(cache[slot].size)memcpy(cache[slot].reply,json,size);}
    cJSON_Delete(reply);cJSON_Delete(root);
    uab_secure_zero(parser.data,sizeof(parser.data));
}
void uab_config_service_poll(uab_config_t *committed,bool network_transaction,bool streaming){
    if(!usb_runtime_maintenance())return;
    bool connected=usb_cdc_config_connected();
    if(was_connected&&!connected&&!save_pending&&!forget_pending){if(pending)rollback(committed,"USB_DISCONNECTED");uab_secure_zero(&parser,sizeof(parser));}
    was_connected=connected;
    if(pending&&!save_pending&&ms()>deadline)rollback(committed,"TRANSACTION_EXPIRED");
    if(pending&&applied&&!save_pending&&strcmp(last_stage,"WAIT_CONFIRM")&&uab_net_link_snapshot()->ready){strcpy(last_stage,"WAIT_CONFIRM");deadline=ms()+60000;}
    if(save_pending&&save_deadline&&ms()>save_deadline){save_pending=forget_pending=false;rollback(committed,"USB_TX_TIMEOUT");}
    if((save_pending||forget_pending)&&ms()>=save_at&&(usb_cdc_config_tx_idle()||!connected)){
        bool ok=true;
        if(save_pending){if(!forget_pending){candidate.revision=committed->revision+1;snprintf(candidate.last_transaction_id,33,"%s",transaction);}ok=uab_config_service_save(&candidate);if(ok)*committed=candidate;save_pending=false;}
        if(ok&&forget_pending){if(!usb_runtime_pause_for_flash())ok=false;else{uab_net_shutdown();ok=uab_config_finish_forget(committed);uab_net_configure(&committed->wifi);usb_runtime_resume_after_flash();}}
        if(ok){pending=applied=forget_pending=false;strcpy(last_stage,"COMMITTED");last_error="OK";deadline=0;uab_secure_zero(&candidate,sizeof(candidate));}
        else{last_error="FLASH_VERIFY_FAILED";if(committed->forget_pending){forget_pending=true;save_at=ms()+5000;strcpy(last_stage,"RECOVERY_REQUIRED");}else{forget_pending=false;rollback(committed,"FLASH_VERIFY_FAILED");}}
    }
    if(exit_at&&ms()>=exit_at&&usb_cdc_config_tx_idle()){watchdog_reboot(0,0,0);exit_at=0;}
    if(!connected||!usb_cdc_config_tx_idle())return;
    /* A bounded 512-byte slice, at most one parsed frame per owner iteration. */
    for(unsigned i=0;i<512;i++){uint8_t byte;if(!usb_cdc_config_read(&byte,1))break;if(uabp_feed(&parser,byte,(uint32_t)ms())){request(committed,network_transaction,streaming);break;}}
}
