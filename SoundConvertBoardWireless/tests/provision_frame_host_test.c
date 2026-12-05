#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "../protocol/uab_provision_frame.c"
#include "../config/uab_wifi_config.c"
static unsigned checks;
#define CHECK(x) do{checks++;assert(x);}while(0)
int main(void){
    CHECK(uab_crc32((const uint8_t*)"123456789",9)==0xcbf43926u);
    uint8_t frame[4116],data[4096];memset(data,'a',sizeof(data));uabp_parser_t p={0};
    for(unsigned n=0;n<=4096;n+=n<3?1:4093){
        unsigned size=(unsigned)uabp_encode(frame,sizeof(frame),1,73,data,n);CHECK(size==n+20);
        for(unsigned split=0;split<=size;split++){
            memset(&p,0,sizeof(p));unsigned got=0;
            for(unsigned i=0;i<split;i++)got+=uabp_feed(&p,frame[i],i);
            for(unsigned i=split;i<size;i++)got+=uabp_feed(&p,frame[i],i);
            CHECK(got==1&&uabp_get32(p.data+8)==73&&!memcmp(p.data+16,data,n));
        }
    }
    unsigned size=(unsigned)uabp_encode(frame,sizeof(frame),1,3,"{}",2),got=0;
    for(unsigned j=0;j<100;j++)for(unsigned i=0;i<size;i++)got+=uabp_feed(&p,frame[i],i+j*size);CHECK(got==100);
    frame[size-1]^=1;for(unsigned i=0;i<size;i++)CHECK(!uabp_feed(&p,frame[i],i));
    size=(unsigned)uabp_encode(frame,sizeof(frame),1,3,"{}",2);
    for(unsigned i=0;i<9;i++)CHECK(!uabp_feed(&p,frame[i],i));
    CHECK(!uabp_feed(&p,0,3000));for(unsigned i=0;i<size;i++)got=uabp_feed(&p,frame[i],3001+i);CHECK(got);
    frame[12]=1;frame[13]=0x10;for(unsigned i=0;i<16;i++)CHECK(!uabp_feed(&p,frame[i],i));CHECK(p.used==0);
    CHECK(!uabp_encode(frame,sizeof(frame),1,1,data,4097));
    /* Fixed-seed noisy input with valid messages interspersed: bounded parser. */
    uint32_t seed=123;got=0;size=(unsigned)uabp_encode(frame,sizeof(frame),1,1,"{}",2);
    for(unsigned i=0;i<10000;i++){seed=seed*1664525u+1013904223u;uabp_feed(&p,(uint8_t)(seed>>24),i);if(i%100==0)for(unsigned j=0;j<size;j++)got+=uabp_feed(&p,frame[j],i);CHECK(p.used<=4116);}CHECK(got==100);
    uab_wifi_config_t c={.ssid_len=32,.security=1,.password_len=8,.country="CN"};memset(c.ssid,'x',32);memcpy(c.password,"12345678",8);CHECK(!uab_wifi_config_validate(&c,false));
    c.password_len=7;CHECK(uab_wifi_config_validate(&c,false));c.password_len=64;c.credential_type=1;memset(c.password,'a',64);CHECK(!uab_wifi_config_validate(&c,false));c.password[3]='g';CHECK(uab_wifi_config_validate(&c,false));
    c.security=0;CHECK(uab_wifi_config_validate(&c,false));c.credential_type=c.password_len=0;CHECK(!uab_wifi_config_validate(&c,false));c.country[0]='Z';CHECK(uab_wifi_config_validate(&c,false));
    memset(&c,0,sizeof(c));CHECK(!uab_wifi_config_validate(&c,true));CHECK(uab_wifi_config_validate(&c,false));
    printf("PASS: %u production UABP split/CRC/timeout/noise/credential checks\n",checks);return 0;
}
