// Host regression uses the production packetizer and an independent SBC decoder from the SDK.
#include <assert.h>
#include <math.h>
#include <stdio.h>
#include "uab_sbc.h"
#include "oi_codec_sbc.h"

static void write_stream(FILE *out, unsigned rate, unsigned width, unsigned pool) {
    OI_CODEC_SBC_DECODER_CONTEXT reference = {0};
    OI_CODEC_SBC_CODEC_DATA_STEREO memory = {0};
    assert(OI_CODEC_SBC_DecoderReset(&reference, memory.data, sizeof memory, 2, 2, 0) == 0);
    uab_audio_tx_t tx = {0};
    usb_audio_block_t block = {.sample_rate=rate, .sample_format=width==3 ? 2 : 1, .generation=3};
    uab_sbc_reset();
    unsigned seq = 0, samples = 0;
    for (unsigned ms=1; seq<8; ms++) {
        block.frames = ms*rate/1000 - samples;
        block.sample_index = samples;
        for (unsigned f=0; f<block.frames; f++, samples++) {
            for (unsigned ch=0; ch<2; ch++) {
                int s = (int)(21000 * sin(samples*(ch ? .179 : .071)) + 8000 * cos(samples*.019));
                unsigned at = (f*2+ch)*width;
                if (width==3) block.pcm[at++] = 0x73;
                block.pcm[at] = (uint8_t)s;
                block.pcm[at+1] = (uint8_t)((unsigned)s >> 8);
            }
        }
        assert(uab_sbc_push(&tx,&block,1,3,seq,4,pool));
        if (!tx.length) continue;
        const OI_BYTE *frame=tx.packet+48;
        OI_UINT32 bytes=tx.length-48, pcm_bytes=512;
        int16_t pcm[256];
        assert(bytes==13+2*pool && frame[2]==pool);
        assert(tx.packet[4]==2 && tx.packet[38]==UAB_CODEC_SBC && tx.packet[32]==0 && tx.packet[33]==128);
        assert(OI_CODEC_SBC_DecodeFrame(&reference,&frame,&bytes,pcm,&pcm_bytes)==0 && bytes==0 && pcm_bytes==512);
        assert(fwrite(&tx.length,2,1,out)==1 && fwrite(tx.packet,1,tx.length,out)==tx.length);
        assert(fwrite(pcm,1,pcm_bytes,out)==pcm_bytes);
        tx.length = 0;
        seq++;
    }
}
int main(int argc,char **argv) {
    assert(argc==2);
    FILE *out=fopen(argv[1],"wb");
    assert(out);
    const unsigned pools[]={2,16,32,51,64};
    for(unsigned width=2;width<=3;width++)
        for(unsigned rate=44100;rate<=48000;rate+=3900)
            for(unsigned i=0;i<sizeof pools/sizeof *pools;i++) write_stream(out,rate,width,pools[i]);
    assert(fclose(out)==0);
    puts("PASS: 160 SBC frames at two rates, two PCM widths and five bitpools decoded by the SDK reference");
    return 0;
}
