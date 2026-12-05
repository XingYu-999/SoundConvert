#ifndef UAB_WIFI_CONFIG_H
#define UAB_WIFI_CONFIG_H
#include <stdint.h>
#include <stdbool.h>
typedef struct {
    uint8_t ssid_len, ssid[32];
    uint8_t security; /* 0=open, 1=WPA2/AES */
    uint8_t credential_type; /* 0=passphrase, 1=64 hex PSK */
    uint8_t password_len, password[64];
    char country[3];
    bool bssid_set;
    uint8_t bssid[6];
} uab_wifi_config_t;
const char *uab_wifi_config_validate(const uab_wifi_config_t *config, bool allow_empty);
void uab_secure_zero(void *data, unsigned size);
#endif
