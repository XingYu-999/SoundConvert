#include "uab_provision_frame.h"
#include <string.h>
uint32_t uabp_get32(const uint8_t *p) { return p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24); }
static void put32(uint8_t *p,uint32_t n) { for(unsigned i=0;i<4;i++)p[i]=(uint8_t)(n>>(8*i)); }
uint32_t uab_crc32(const uint8_t *data,size_t size) { uint32_t c=~0u;while(size--){c^=*data++;for(unsigned i=0;i<8;i++)c=(c>>1)^(0xedb88320u&(0u-(c&1)));}return ~c; }
bool uabp_feed(uabp_parser_t *p,uint8_t b,uint32_t now) {
    if(p->used && (uint32_t)(now-p->last_ms)>2000){memset(p->data,0,sizeof(p->data));p->used=0;p->rejected++;}
    p->last_ms=now;
    if(p->used==UABP_FRAME_MAX){memset(p->data,0,sizeof(p->data));p->used=0;p->rejected++;}
    p->data[p->used++]=b;
    /* At most 16 bytes slide for a bad header, never trust unvalidated size. */
    while(p->used && memcmp(p->data,"UABP",p->used<4?p->used:4)){memmove(p->data,p->data+1,--p->used);p->rejected++;}
    if(p->used<16)return false;
    unsigned n=uabp_get32(p->data+12);
    if(p->data[4]!=1 || p->data[5]!=1 || p->data[6] || p->data[7] || !uabp_get32(p->data+8) || n>UABP_PAYLOAD_MAX){memset(p->data,0,sizeof(p->data));p->used=0;p->rejected++;return false;}
    if(p->used<20+n)return false;
    p->used=0;
    if(uab_crc32(p->data,16+n)!=uabp_get32(p->data+16+n)){p->rejected++;return false;}
    return true;
}
size_t uabp_encode(uint8_t *out,size_t cap,uint8_t type,uint32_t id,const void *payload,size_t n) {
    if(n>UABP_PAYLOAD_MAX || cap<n+20)return 0;
    memcpy(out,"UABP",4);out[4]=1;out[5]=type;out[6]=out[7]=0;put32(out+8,id);put32(out+12,(uint32_t)n);
    memcpy(out+16,payload,n);put32(out+16+n,uab_crc32(out,16+n));return n+20;
}
