#ifndef R02_PAPER_H
#define R02_PAPER_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define R02_IMAGE_SIZE 5000u
#define R02_NOTE_PAGE 2u
#define R02_STARTUP_PAGE 3u
#define R02_STATIC_PAGE 4u
#define R02_TOTAL_PAGES 5u
#define R02_STARTUP_TEXT_MAX 120u
/* 5,000 bitmap bytes, one length byte, UTF-8 text, and zero padding. */
#define R02_STARTUP_RECORD_SIZE (R02_IMAGE_SIZE + 128u)

uint32_t r02_crc32(const uint8_t *bytes, size_t length);
void r02_pages_init(void);
void r02_pages_message(uint8_t type, const uint8_t *payload, uint8_t length);
void r02_pages_key(bool down, uint32_t tick);
void r02_pages_set_online(bool online);
void r02_pages_set_reader(bool enabled);
bool r02_pages_take_long_press(void);
uint8_t r02_pages_take_reader_start(void);
void r02_pages_resume(void);
void r02_static_decode(uint8_t *bitmap);
void r02_pages_poll(uint32_t tick, void (*idle)(void));
/* Monitoring, books and USB storage own the display in mutually exclusive modes.
 * Keep the physical base untouched while rendering or receiving another frame. */
extern uint8_t r02_previous_frame[R02_IMAGE_SIZE], r02_next_frame[R02_IMAGE_SIZE];
bool r02_status_draw(bool same_page, uint32_t tick, void (*idle)(void));
bool r02_panel_fast(const uint8_t *bitmap,const uint8_t *old,void (*idle)(void));
bool r02_panel_refresh(const uint8_t *bitmap, void (*idle)(void));
bool r02_memo_load(uint8_t *bitmap);
bool r02_memo_store(const uint8_t *bitmap);
bool r02_startup_load(uint8_t *record);
bool r02_startup_store(const uint8_t *record);
bool r02_memo_ecc_fault(void);

#endif
