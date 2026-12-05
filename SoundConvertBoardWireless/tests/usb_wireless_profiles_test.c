#include <assert.h>
#include <stdio.h>
#include <string.h>
#include "../usb/usb_descriptor_profile_builder.h"
int main(int argc,char**argv){
    assert(argc==2);uint8_t source[2048];FILE*f=fopen(argv[1],"rb");assert(f);size_t size=fread(source,1,sizeof(source),f);fclose(f);assert(size>0&&size<sizeof(source));unsigned checks=0;
    for(unsigned profile=0;profile<USB_PROFILE_COUNT;profile++)for(unsigned compat=0;compat<2;compat++){
        usb_descriptor_set_t set;usb_descriptor_options_t options={1,USB_MIC_DEFAULT_MASK,profile,compat};assert(usb_descriptor_profile_build(&options,&set,source,size));
        unsigned itf=0,alt=0,play=0,mic=0,cdc=0;
        for(unsigned at=0;at<set.length;at+=set.configuration[at]){uint8_t*d=set.configuration+at;
            if(d[1]==4){itf=d[2];alt=d[3];if(d[5]==2||d[5]==10)cdc++;}
            if(d[1]==0x24&&d[2]==2&&alt){assert(d[5]==2&&d[6]==16&&d[8]==0x80&&d[9]==0xbb&&d[10]==0);if(itf==1){assert(d[4]==2);play++;}else{assert(itf==2&&d[4]==1);mic++;}}
        }
        assert(play==1&&mic==(profile==USB_PROFILE_HEADPHONES?0:1)&&!cdc);checks++;
    }
    printf("PASS: %u production wireless 48k16 descriptor profiles; no CDC in normal audio mode\n",checks);return 0;
}
