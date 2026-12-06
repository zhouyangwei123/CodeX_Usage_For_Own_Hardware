#ifndef R02_SDCARD_H
#define R02_SDCARD_H

#include <stdbool.h>
#include <stdint.h>

#define R02_SECTOR_SIZE 512u

typedef struct {
    uint64_t sectors;
    bool block_addressed;
    bool write_protected;
} r02_sd_info;

void r02_sd_off(void);
bool r02_sd_inserted(void);
bool r02_sd_open(r02_sd_info *info, void (*idle)(void));
unsigned r02_sd_read(uint32_t lba, unsigned blocks, uint8_t *data);
unsigned r02_sd_write(uint32_t lba, unsigned blocks, const uint8_t *data);
bool r02_sd_sync(void);

#endif
