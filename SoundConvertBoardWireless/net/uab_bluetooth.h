#pragma once
#include "uab_net.h"
#define UAB_BT_ENDPOINT 8
// Private byte streams. Only the original control SPP service is advertised.
enum { UAB_BT_PLAYBACK=2, UAB_BT_CAPTURE=3 };
bool uab_bt_address(char out[16]);
bool uab_bt_media_active(void);
uint32_t uab_bt_media_id(unsigned channel);
bool uab_bt_media_send(unsigned channel,uint32_t connection,const uint8_t *data,unsigned size);
int uab_bt_media_read(unsigned channel,uint32_t connection,uint8_t *data,unsigned capacity);
void uab_bt_media_poll(void);
void uab_bt_media_bind(unsigned channel,bool bound);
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
