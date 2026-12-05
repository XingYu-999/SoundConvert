#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "../uab_boot.c"
static bool saved=true,jumper,unknown,forget,requested_mode,maintenance,enabled,invalid;
static usb_audio_status_t status;
static unsigned checks,starts,consumed;
#define CHECK(x) do{checks++;assert(x);}while(0)
void gpio_init(unsigned gpio){CHECK(gpio==2);}void gpio_set_dir(unsigned gpio,bool out){CHECK(gpio==2&&!out);}void gpio_pull_up(unsigned gpio){CHECK(gpio==2);}bool gpio_get(unsigned gpio){CHECK(gpio==2);return !jumper;}void sleep_ms(unsigned ms){CHECK(ms==2);}
void usb_runtime_select(bool value){maintenance=value;}bool usb_runtime_maintenance(void){return maintenance;}
bool usb_runtime_consume_maintenance_request(void){consumed++;return requested_mode;}
bool uab_config_read_only(void){return unknown;}
bool uab_config_load(uab_config_t*c){if(!saved)return false;c->revision=10;c->formats_mask=USB_FORMAT_ALL;c->hi_res_enabled=true;c->capture_formats_mask=USB_MIC_FORMAT_ALL;c->wifi.ssid_len=3;memcpy(c->wifi.ssid,"Lab",3);c->forget_pending=forget;return true;}
void usb_audio_init(void){status.state=USB_AUDIO_STOPPED;}
void usb_audio_get_names(char*a,char*b,char*c){strcpy(a,"Wireless");strcpy(b,"Test");strcpy(c,"Audio");}
bool usb_audio_set_names(const char*a,const char*b,const char*c){(void)a;(void)b;(void)c;return !invalid;}
bool usb_audio_apply_descriptor_options(const usb_descriptor_options_t*o){CHECK(o->formats_mask==1&&o->capture_formats_mask==USB_MIC_DEFAULT_MASK);return true;}
void usb_audio_set_enabled(bool value){enabled=value;if(value)starts++;}
void usb_audio_task(void){if(enabled)status.state=USB_AUDIO_RUNNING;}
void usb_audio_get_status(usb_audio_status_t*out){*out=status;}
int main(int argc,char**argv){
    const char *scenario=argc>1?argv[1]:"saved";
    saved=strcmp(scenario,"defaults")!=0;jumper=!strcmp(scenario,"jumper");unknown=!strcmp(scenario,"unknown");forget=!strcmp(scenario,"forget");requested_mode=!strcmp(scenario,"request");invalid=!strcmp(scenario,"invalid");
    bool expected=(!UAB_USB_ONLY&&!saved)||jumper||unknown||forget||requested_mode;
    uab_config_t c;CHECK(uab_boot_initialize(&c)==!invalid);CHECK(maintenance==expected&&consumed==1);CHECK(starts==(!expected&&!invalid?1:0));CHECK(c.formats_mask==1&&!c.hi_res_enabled&&c.capture_formats_mask==USB_MIC_DEFAULT_MASK);
    enabled=false;status.state=USB_AUDIO_STOPPED;CHECK(!uab_boot_initialize(&c));CHECK(starts==(!expected&&!invalid?1:0));CHECK(!uab_boot_auto_start_pending());
    printf("PASS: %u wireless boot/maintenance/recovery/48k/one-shot checks (%s)\n",checks,scenario);return 0;
}
