#ifndef UAB_CONFIG_SERVICE_H
#define UAB_CONFIG_SERVICE_H
#include "uab_config_store.h"
#include "cJSON.h"
const char *uab_wifi_control(uab_config_t *committed,const char *op,cJSON *args,bool busy,cJSON **data);
void uab_wifi_control_poll(uab_config_t *committed);
void uab_config_service_init(uab_config_t *committed,uint64_t boot_id,const char *device_id);
void uab_config_service_poll(uab_config_t *committed,bool network_transaction,bool streaming);
bool uab_config_service_busy(void);
bool uab_config_service_save(const uab_config_t *config);
#endif
