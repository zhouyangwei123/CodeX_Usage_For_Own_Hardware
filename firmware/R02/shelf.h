#ifndef R02_SHELF_H
#define R02_SHELF_H
#include "paper.h"
unsigned shelf_text_size(void);
unsigned shelf_weight(void);
void shelf_close(void);
void shelf_tick(void);
void shelf_request(const uint8_t *p,unsigned n,bool busy);
bool shelf_draw(unsigned key, uint8_t *pixels);
bool shelf_take_open(void);
#endif
