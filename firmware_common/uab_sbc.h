#pragma once
#include "uab_audio_tx.h"
#include <string.h>

enum { UAB_CODEC_PCM, UAB_CODEC_IMA, UAB_CODEC_SBC, UAB_CODEC_INVALID };
enum { UAB_SBC_FRAMES = 128, UAB_SBC_MIN_BITPOOL = 2, UAB_SBC_MAX_BITPOOL = 64, UAB_SBC_DEFAULT_BITPOOL = 51 };

static inline uint8_t uab_codec_id(const char *name) {
    if (!name || strcmp(name, "pcm") == 0) return UAB_CODEC_PCM;
    if (strcmp(name, "ima_adpcm") == 0) return UAB_CODEC_IMA;
    if (strcmp(name, "sbc") == 0) return UAB_CODEC_SBC;
    return UAB_CODEC_INVALID;
}

static inline const char *uab_codec_name(uint8_t codec) {
    static const char *const names[] = {"pcm", "ima_adpcm", "sbc"};
    return names[codec];
}

static inline bool uab_sbc_sample_rate(uint32_t rate) { return rate == 44100 || rate == 48000; }
static inline unsigned uab_packet_frames(uint8_t codec, uint32_t rate) {
    return codec == UAB_CODEC_SBC ? UAB_SBC_FRAMES : (rate + 999) / 1000;
}

// Core 1 owns the sole playback encoder. Each USB block at these rates completes at most one frame.
void uab_sbc_reset(void);
bool uab_sbc_push(uab_audio_tx_t *tx, const usb_audio_block_t *block, uint32_t id,
                  uint32_t epoch, uint32_t sequence, uint64_t token, uint8_t bitpool);
