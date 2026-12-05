#include "usb_runtime.h"
#include "usb_audio.h"
#include "usb_cdc_config.h"
#include "uab_watchdog.h"
#include "tusb.h"
#include "pico/stdlib.h"
#include "hardware/watchdog.h"
#include "hardware/structs/watchdog.h"
#include <stdatomic.h>
static bool maintenance,initialized;
static atomic_bool pause_requested,paused,suspended;
#define MAINTENANCE_COOKIE 0x5541424du
void usb_runtime_select(bool value){maintenance=value;}
bool usb_runtime_maintenance(void){return maintenance;}
void usb_runtime_request_maintenance(void){watchdog_hw->scratch[0]=MAINTENANCE_COOKIE;watchdog_hw->scratch[1]=~MAINTENANCE_COOKIE;}
bool usb_runtime_consume_maintenance_request(void){bool result=watchdog_caused_reboot()&&watchdog_hw->scratch[0]==MAINTENANCE_COOKIE&&watchdog_hw->scratch[1]==~MAINTENANCE_COOKIE;watchdog_hw->scratch[0]=watchdog_hw->scratch[1]=0;return result;}
void usb_runtime_task(void){
    atomic_store_explicit(&suspended,tud_suspended(),memory_order_release);
    if(!maintenance){
        if(atomic_load_explicit(&pause_requested,memory_order_acquire)){
            atomic_store_explicit(&paused,true,memory_order_release);return;
        }
        atomic_store_explicit(&paused,false,memory_order_release);
        usb_audio_task();return;
    }
    if(!initialized){tusb_rhport_init_t init={.role=TUSB_ROLE_DEVICE,.speed=TUSB_SPEED_FULL};initialized=tusb_init(0,&init);}
    if(!initialized)return;
    if(atomic_load_explicit(&pause_requested,memory_order_acquire)){
        if(!atomic_load(&paused)){tud_disconnect();atomic_store_explicit(&paused,true,memory_order_release);}return;
    }
    if(atomic_exchange(&paused,false))tud_connect();
    tud_task_ext(0,false);usb_cdc_config_task();
}
bool usb_runtime_flash_paused(void){return atomic_load(&paused) && atomic_load(&pause_requested);}
bool usb_runtime_pause_for_flash(void){
    atomic_store_explicit(&pause_requested,true,memory_order_release);
    uint32_t began=time_us_32();while(!atomic_load_explicit(&paused,memory_order_acquire)){uab_watchdog_core1_heartbeat();if((uint32_t)(time_us_32()-began)>500000){atomic_store(&pause_requested,false);return false;}tight_loop_contents();}return true;
}
void usb_runtime_resume_after_flash(void){atomic_store_explicit(&pause_requested,false,memory_order_release);}
bool usb_runtime_suspended(void){return atomic_load_explicit(&suspended,memory_order_acquire);}
