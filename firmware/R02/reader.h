#ifndef R02_READER_H
#define R02_READER_H

#include "sdcard.h"

typedef enum { R02_READER_READY, R02_READER_NO_CARD, R02_READER_EJECTED, R02_READER_ERROR } r02_reader_state;

typedef struct {
    r02_reader_state state;
    r02_sd_info card;
    uint64_t read_bytes, written_bytes;
} r02_reader_status;

void r02_reader_enter(void (*idle)(void));
void r02_reader_probe(bool enabled);
void r02_reader_leave(void);
void r02_reader_poll(bool leaving, void (*idle)(void));
const r02_reader_status *r02_reader_get_status(void);
bool r02_reader_take_attention(void);
bool r02_reader_prevented(void);
void r02_reader_prevent(bool prevent);
bool r02_reader_start(void (*idle)(void));
bool r02_reader_eject(void);
void r02_reader_activity(void);
void r02_reader_count(unsigned blocks, bool write);
void r02_reader_io_error(void);
uint32_t r02_reader_now(void);

#endif
