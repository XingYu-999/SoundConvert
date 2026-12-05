#include "uab_wifi_config.h"
#include <string.h>
void uab_secure_zero(void *data, unsigned size) { volatile uint8_t *p=data; while(size--) *p++=0; }
const char *uab_wifi_config_validate(const uab_wifi_config_t *c, bool allow_empty) {
    if (!c) return "INVALID_CONFIG";
    if (!c->ssid_len && allow_empty) return c->password_len || c->security || c->credential_type || c->bssid_set ? "INVALID_CONFIG" : NULL;
    if (!c->ssid_len || c->ssid_len>32 || c->password_len>64) return "INVALID_CONFIG";
    if (c->country[2] || (strcmp(c->country,"XX") && strcmp(c->country,"CN") && strcmp(c->country,"US") &&
        strcmp(c->country,"GB") && strcmp(c->country,"DE") && strcmp(c->country,"JP"))) return "INVALID_COUNTRY";
    if (c->security>1 || c->credential_type>1) return "UNSUPPORTED_SECURITY";
    if (!c->security) return c->password_len || c->credential_type ? "INVALID_CONFIG" : NULL;
    if (c->credential_type) {
        if(c->password_len!=64) return "INVALID_CONFIG";
        for(unsigned i=0;i<64;i++) if(!((c->password[i]>='0'&&c->password[i]<='9')||(c->password[i]>='a'&&c->password[i]<='f')||(c->password[i]>='A'&&c->password[i]<='F'))) return "INVALID_CONFIG";
    } else {
        if(c->password_len<8 || c->password_len>63) return "INVALID_CONFIG";
        for(unsigned i=0;i<c->password_len;i++) if(c->password[i]<32 || c->password[i]>126) return "INVALID_CONFIG";
    }
    if(c->bssid_set) { unsigned any=0;for(unsigned i=0;i<6;i++)any|=c->bssid[i];if(!any||(c->bssid[0]&1))return "INVALID_CONFIG"; }
    return NULL;
}
