#pragma once
#include "uab_net.h"
#define UAB_BT_ENDPOINT 8
void uab_bt_set_identity(const char *id);
void uab_bt_start(void);
void uab_bt_set_suspended(bool value);
void uab_bt_stop(void);
void uab_bt_close(void);
uab_net_state_t uab_bt_state(void);
bool uab_bt_accept(void);
unsigned uab_bt_available(void);
int uab_bt_read(uint8_t *out,unsigned size);
int uab_bt_write(const uint8_t *data,unsigned size);
