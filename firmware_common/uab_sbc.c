#include "uab_sbc.h"
#include "sbc_encoder.h"

static SBC_ENC_PARAMS encoder;
static int16_t samples[2 * UAB_SBC_FRAMES];
static unsigned buffered;
static uint32_t rate, generation;
static uint8_t format;
static uint64_t next_sample;

void uab_sbc_reset(void) {
    rate = 0;
    buffered = 0;
}

static void start_frame_sequence(const usb_audio_block_t *block, uint8_t bitpool) {
    memset(&encoder, 0, sizeof encoder);
    encoder.s16NumOfBlocks = 16;
    encoder.s16NumOfSubBands = 8;
    encoder.s16ChannelMode = SBC_JOINT_STEREO;
    encoder.s16AllocationMethod = SBC_LOUDNESS;
    encoder.s16BitPool = bitpool;
    encoder.s16SamplingFreq = block->sample_rate == 48000 ? SBC_sf48000 : SBC_sf44100;
    SBC_Encoder_Init(&encoder);
    rate = block->sample_rate;
    generation = block->generation;
    format = block->sample_format;
    buffered = 0;
}

bool uab_sbc_push(uab_audio_tx_t *tx, const usb_audio_block_t *block, uint32_t id,
                  uint32_t epoch, uint32_t sequence, uint64_t token, uint8_t bitpool) {
    if (tx->length || !uab_sbc_sample_rate(block->sample_rate) || block->frames > 48 ||
        (block->sample_format != 1 && block->sample_format != 2) ||
        bitpool < UAB_SBC_MIN_BITPOOL || bitpool > UAB_SBC_MAX_BITPOOL) return false;
    if (rate != block->sample_rate || generation != block->generation ||
        next_sample != block->sample_index || format != block->sample_format || encoder.s16BitPool != bitpool)
        start_frame_sequence(block, bitpool);

    const unsigned width = format == 2 ? 3 : 2;
    const uint8_t *pcm = block->pcm + width - 2;  // signed high 16 bits of S16LE or packed S24LE
    for (unsigned frame = 0; frame < block->frames; frame++) {
        for (unsigned ch = 0; ch < 2; ch++, pcm += width)
            samples[2 * buffered + ch] = (int16_t)((uint16_t)pcm[0] | ((uint16_t)pcm[1] << 8));
        if (++buffered == UAB_SBC_FRAMES) {
            uint64_t first = block->sample_index + frame + 1 - UAB_SBC_FRAMES;
            encoder.ps16PcmBuffer = samples;
            encoder.pu8Packet = tx->packet + 48;
            SBC_Encoder(&encoder);
            uab_audio_write_header(tx->packet, id, epoch, sequence, token, first, rate,
                                   UAB_SBC_FRAMES, format, UAB_CODEC_SBC, encoder.u16PacketLength);
            tx->length = 48 + encoder.u16PacketLength;
            tx->captured_us = block->captured_us;  // transmit deadline starts when the frame is complete
            tx->generation = generation;
            tx->stream_id = id;
            tx->token = token;
            buffered = 0;
        }
    }
    next_sample = block->sample_index + block->frames;
    return true;
}
