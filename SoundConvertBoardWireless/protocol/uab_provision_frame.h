#ifndef UAB_PROVISION_FRAME_H
#define UAB_PROVISION_FRAME_H
#include <stddef.h>
#include <stdint.h>
#include <stdbool.h>
#define UABP_PAYLOAD_MAX 4096u
#define UABP_FRAME_MAX 4116u
typedef struct { uint8_t data[UABP_FRAME_MAX]; unsigned used; uint32_t last_ms, rejected; } uabp_parser_t;
uint32_t uab_crc32(const uint8_t *data, size_t size);
/* One byte per call, bounded resync; true only for an intact request frame. */
bool uabp_feed(uabp_parser_t *parser, uint8_t byte, uint32_t now_ms);
size_t uabp_encode(uint8_t *out, size_t capacity, uint8_t type, uint32_t id, const void *payload, size_t size);
uint32_t uabp_get32(const uint8_t *p);
#endif
