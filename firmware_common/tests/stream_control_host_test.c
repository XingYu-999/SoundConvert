#include "../uab_stream_control.h"
#include <assert.h>
#include <stdio.h>

int main(void) {
    uint8_t probe[48] = {'U','A','B','A',1,48,0,8};
    probe[11] = 42;
    probe[15] = 1;
    probe[47] = 99;
    for (unsigned direction = 0; direction < 2; ++direction) {
        const char *magic = direction ? "UABM" : "UABA";
        probe[3] = magic[3];
        assert(uab_probe_valid(probe, sizeof probe, magic));
        assert(!uab_probe_valid(probe, 47, magic));
        assert(!uab_probe_valid(probe, 49, magic));
        for (unsigned i = 0; i < 40; ++i) {
            if (i >= 8 && i < 16) continue;
            probe[i] ^= 1;
            assert(!uab_probe_valid(probe, sizeof probe, magic));
            probe[i] ^= 1;
        }
    }
    assert(uab_stream_can_stop(true, UINT32_MAX, UINT32_MAX));
    assert(!uab_stream_can_stop(true, 42, 41));
    assert(!uab_stream_can_stop(true, 42, 0));
    assert(!uab_stream_can_stop(true, 42, (UINT64_C(1) << 32) + 42));
    assert(uab_stream_can_stop(false, 42, 41));
    puts("PASS: playback/capture PROBE fields and session-scoped STOP");
    return 0;
}
