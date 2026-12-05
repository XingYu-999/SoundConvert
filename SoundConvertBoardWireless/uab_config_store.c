#include <string.h>
#include "hardware/flash.h"
#include "hardware/regs/addressmap.h"
#include "pico/flash.h"
#include "usb_audio.h"
#include "usb/usb_runtime.h"
#include "uab_config_store.h"
#include "board/board_config.h"

// Wireless board's physical 16 MiB NOR; never probe the wired 2 MiB offsets.
#define BOARD_FLASH_BYTES UAB_FLASH_BYTES
#define SLOT_BYTES 4096u
#define STORE_OFFSET (BOARD_FLASH_BYTES - 2u * SLOT_BYTES)
#define RECORD_BYTES 2048u
#define PAYLOAD_OFFSET 32u
#define LEGACY_PAYLOAD_BYTES 784u
#define PAYLOAD_BYTES (960u + 3u * 109u)
_Static_assert(PAYLOAD_OFFSET + PAYLOAD_BYTES <= RECORD_BYTES, "record size");
#define COMMIT_OFFSET (SLOT_BYTES - FLASH_PAGE_SIZE)
_Static_assert(RECORD_BYTES <= COMMIT_OFFSET, "commit page overlap");
#define MAGIC 0x43424155u // UABC
#define COMMIT_MAGIC 0x4b4f4241u
extern uint8_t __flash_binary_end[];
static uint8_t record[RECORD_BYTES] __attribute__((aligned(4)));
static uint8_t commit_page[FLASH_PAGE_SIZE] __attribute__((aligned(4)));

static uint32_t get32(const uint8_t *p) {
  return (uint32_t)p[0] | ((uint32_t)p[1]<<8) | ((uint32_t)p[2]<<16) | ((uint32_t)p[3]<<24);
}
static uint64_t get64(const uint8_t *p) { return get32(p) | ((uint64_t)get32(p+4)<<32); }
static void put32(uint8_t *p, uint32_t v) {
  p[0]=(uint8_t)v; p[1]=(uint8_t)(v>>8); p[2]=(uint8_t)(v>>16); p[3]=(uint8_t)(v>>24);
}
static void put64(uint8_t *p, uint64_t v) { put32(p,(uint32_t)v); put32(p+4,(uint32_t)(v>>32)); }
static uint32_t crc32(const uint8_t *data, unsigned length) {
  uint32_t crc=0xffffffff;
  for (unsigned i=0; i<length; ++i) {
    crc^=data[i];
    for (unsigned bit=0; bit<8; ++bit) crc=(crc>>1) ^ (0xedb88320u & (0u-(crc&1u)));
  }
  return ~crc;
}
static uint32_t header_crc(const uint8_t *p){
  if(get32(p+4)<9)return crc32(p,24);
  uint8_t header[32];memcpy(header,p,32);memset(header+24,0,4);return crc32(header,32);
}
static const uint8_t *slot_address(unsigned slot) {
  return (const uint8_t *)(XIP_NOCACHE_NOALLOC_NOTRANSLATE_BASE + STORE_OFFSET + slot*SLOT_BYTES);
}
static bool valid_config(const uab_config_t *c) {
  return c && !uab_wifi_config_validate(&c->wifi,true) && memchr(c->last_transaction_id,0,33) && uab_indicator_mode_valid(c->indicator_mode) && usb_profile_valid(c->device_profile) && c->mode <= 1 && c->revision && (!c->formats_mask||usb_formats_valid(c->formats_mask)) &&
    (!c->capture_formats_mask||usb_mic_mask_valid(c->capture_formats_mask)) && memchr(c->product, 0, sizeof(c->product)) && memchr(c->manufacturer, 0, sizeof(c->manufacturer)) &&
    memchr(c->playback, 0, sizeof(c->playback)) &&
    usb_audio_validate_name(c->product) && usb_audio_validate_name(c->manufacturer) &&
    usb_audio_validate_name(c->playback);
}
static void encode_wifi(uint8_t *p,const uab_wifi_config_t *w){
  memcpy(p,w->country,2);p[2]=w->ssid_len;memcpy(p+3,w->ssid,32);
  p[35]=w->security;p[36]=w->credential_type;p[37]=w->password_len;memcpy(p+38,w->password,64);
  p[102]=w->bssid_set;memcpy(p+103,w->bssid,6);
}
static bool decode_wifi(const uint8_t *p,uab_wifi_config_t *w){
  memcpy(w->country,p,2);w->ssid_len=p[2];memcpy(w->ssid,p+3,32);
  w->security=p[35];w->credential_type=p[36];w->password_len=p[37];memcpy(w->password,p+38,64);
  w->bssid_set=p[102]!=0;memcpy(w->bssid,p+103,6);
  return p[102]<=1 && !uab_wifi_config_validate(w,true);
}
static void encode(uint8_t *p, const uab_config_t *c) {
  // Explicit encoding avoids struct padding, compiler ABI and endianness dependence.
  memset(p,0,PAYLOAD_BYTES);
  p[796]=1;encode_wifi(p+797,&c->wifi);
  p[906]=c->forget_pending;memcpy(p+907,c->last_transaction_id,33);p[940]=c->follow_pc_disabled;
  for(unsigned i=0;i<3;i++)encode_wifi(p+960+109*i,&c->previous_wifi[i]);
  put64(p,c->revision); p+=8;
  memcpy(p,c->product,strlen(c->product)+1); p+=253;
  memcpy(p,c->manufacturer,strlen(c->manufacturer)+1); p+=253;
  memcpy(p,c->playback,strlen(c->playback)+1); p+=253;
  *p++=c->mode;
  memcpy(p,c->ip,4); memcpy(p+4,c->mask,4); memcpy(p+8,c->gateway,4); memcpy(p+12,c->dns,4);
  p[16]=c->hi_res_enabled ? 1 : 0;
  put32(p+17,c->formats_mask?c->formats_mask:usb_formats_legacy(c->hi_res_enabled));
  put32(p+21,c->capture_formats_mask?c->capture_formats_mask:USB_MIC_DEFAULT_MASK);
  p[25]=c->device_profile;p[26]=c->hid_consumer_compat?1:0;p[27]=c->indicator_mode;
}
static bool decode(const uint8_t *p, uab_config_t *c, uint32_t version) {
  memset(c,0,sizeof(*c));
  if(version>=9){
    if(p[796]!=1 || p[906]>1 || !decode_wifi(p+797,&c->wifi))return false;
    c->forget_pending=p[906];memcpy(c->last_transaction_id,p+907,33);
    if(version>=10){
      if(p[940]>1)return false;
      c->follow_pc_disabled=p[940];
      for(unsigned i=0;i<3;i++)if(!decode_wifi(p+960+109*i,&c->previous_wifi[i]))return false;
    }
  }
  c->revision=get64(p); p+=8;
  memcpy(c->product,p,253); p+=253;
  memcpy(c->manufacturer,p,253); p+=253;
  memcpy(c->playback,p,253); p+=253;
  c->mode=*p++;
  memcpy(c->ip,p,4); memcpy(c->mask,p+4,4); memcpy(c->gateway,p+8,4); memcpy(c->dns,p+12,4);
  if (version>=2) { if(p[16]>1)return false; c->hi_res_enabled=p[16]!=0; }
  c->formats_mask=version>=3?get32(p+17):usb_formats_legacy(c->hi_res_enabled);
  c->capture_formats_mask=version>=5?get32(p+21):USB_MIC_DEFAULT_MASK;
  c->device_profile=version>=6?p[25]:USB_PROFILE_DESKTOP_SPEAKER;
  if(version>=7&&p[26]>1)return false;c->hid_consumer_compat=version>=7&&p[26]!=0;
  c->indicator_mode=version>=8?p[27]:UAB_INDICATOR_AUTO;
  if(!usb_formats_valid(c->formats_mask)||!usb_mic_mask_valid(c->capture_formats_mask))return false;
  return valid_config(c);
}
static bool inspect(unsigned slot, uint64_t *sequence, uab_config_t *c) {
  const uint8_t *p=slot_address(slot), *commit=p+COMMIT_OFFSET;
  uint32_t version=get32(p+4), bytes=get32(p+16);
  if (get32(p)!=MAGIC || (version!=1 && version!=2 && version!=3 && version!=4 && version!=5 && version!=6 && version!=7 && version!=8 && version!=9 && version!=10) ||
      bytes!=(version==1 ? LEGACY_PAYLOAD_BYTES : version==2 ? 785u : version==3 ? 789u : version==4 ? 790u : version==5 ? 793u : version==6 ? 794u : version==7 ? 795u : version==8 ? 796u : version==9 ? 960u : PAYLOAD_BYTES) ||
      (version>=9 && get32(p+28)!=UAB_BOARD_ID) || get32(p+24)!=header_crc(p) || get32(p+20)!=crc32(p+PAYLOAD_OFFSET,bytes) ||
      get32(commit)!=COMMIT_MAGIC || get64(commit+4)!=get64(p+8) ||
      get32(commit+12)!=get32(p+20) || get32(commit+16)!=crc32(commit,16)) return false;
  if (!decode(p+PAYLOAD_OFFSET,c,version)) return false;
  *sequence=get64(p+8);
  return *sequence != 0;
}
static int latest_slot(uint64_t *sequence, uab_config_t *c) {
  // Access is exclusive: Core 0 loads at boot, then Core 1 owns the store.
  static uab_config_t scratch;
  int best=-1;uint64_t newest=0;
  for(unsigned i=0;i<2;i++){
    uint64_t seq;
    if(inspect(i,&seq,&scratch) && seq>newest){best=(int)i;newest=seq;*c=scratch;}
  }
  uab_secure_zero(&scratch,sizeof(scratch));*sequence=newest;
  return best;
}
bool uab_config_load(uab_config_t *config) {
  if (!config || !uab_board_flash_valid()) return false;
  uint64_t sequence;
  return latest_slot(&sequence,config)>=0;
}
typedef struct { uint32_t offset; bool commit; } write_request_t;
static void __not_in_flash_func(write_slot)(void *context) {
  const write_request_t *request=context;
  if (request->commit) flash_range_program(request->offset+COMMIT_OFFSET,commit_page,FLASH_PAGE_SIZE);
  else {
    flash_range_erase(request->offset,SLOT_BYTES);
    flash_range_program(request->offset,record,RECORD_BYTES);
  }
}
bool uab_config_read_only(void) {
  if(!uab_board_flash_valid())return true;
  for(unsigned i=0;i<2;i++){const uint8_t *p=slot_address(i);
    if(get32(p)==MAGIC && get32(p+4)>10)return true; /* future schemas must never be erased by this firmware */
  }return false;
}
bool uab_config_save(const uab_config_t *config) {
  if (uab_config_read_only() || !valid_config(config) || (uintptr_t)__flash_binary_end > XIP_BASE+STORE_OFFSET) return false;
  usb_audio_status_t usb;
  usb_audio_get_status(&usb);
  if (usb.state != USB_AUDIO_STOPPED && !usb_runtime_flash_paused()) return false;
  uab_config_t existing;
  uint64_t sequence=0;
  int previous=latest_slot(&sequence,&existing);
  if (sequence==UINT64_MAX) return false;
  memset(record,0xff,sizeof(record));
  encode(record+PAYLOAD_OFFSET,config);
  if (previous>=0 && get32(slot_address((unsigned)previous)+4)==10 && !memcmp(slot_address((unsigned)previous)+PAYLOAD_OFFSET,
                            record+PAYLOAD_OFFSET,PAYLOAD_BYTES)) return true;
  put32(record,MAGIC); put32(record+4,10); put64(record+8,sequence+1);
  put32(record+16,PAYLOAD_BYTES);
  put32(record+20,crc32(record+PAYLOAD_OFFSET,PAYLOAD_BYTES));
  put32(record+28,UAB_BOARD_ID);
  put32(record+24,header_crc(record));
  unsigned next=previous==0 ? 1 : 0;
  write_request_t request={STORE_OFFSET+next*SLOT_BYTES,false};
  if (flash_safe_execute(write_slot,&request,1000)!=PICO_OK) return false;
  // Verify the data before programming a separate one-way commit record.
  if (memcmp(slot_address(next),record,RECORD_BYTES)) return false;
  memset(commit_page,0xff,sizeof(commit_page));
  put32(commit_page,COMMIT_MAGIC); put64(commit_page+4,sequence+1);
  put32(commit_page+12,get32(record+20)); put32(commit_page+16,crc32(commit_page,16));
  request.commit=true;
  int committed_result=flash_safe_execute(write_slot,&request,1000);
  (void)committed_result;
  uint64_t written;
  return inspect(next,&written,&existing) && written==sequence+1;
}

static void __not_in_flash_func(erase_slot)(void *context){flash_range_erase(*(uint32_t*)context,SLOT_BYTES);}
bool uab_config_finish_forget(uab_config_t *config){
  if(!config->forget_pending || config->wifi.ssid_len || config->wifi.password_len || uab_config_read_only())return false;
  uab_config_t current;uint64_t sequence=0;int latest=latest_slot(&sequence,&current);if(latest<0)return false;
  unsigned other=latest==0?1:0;uint32_t offset=STORE_OFFSET+other*SLOT_BYTES;
  if(flash_safe_execute(erase_slot,&offset,1000)!=PICO_OK)return false;
  const uint8_t *p=slot_address(other);for(unsigned i=0;i<SLOT_BYTES;i++)if(p[i]!=255)return false;
  uab_config_t cleared=*config;cleared.forget_pending=false;cleared.revision++;
  if(!uab_config_save(&cleared))return false;*config=cleared;return true;
}
