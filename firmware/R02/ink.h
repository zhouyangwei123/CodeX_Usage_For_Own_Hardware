#ifndef INK_H
#define INK_H
#include <stdint.h>
#include <stdbool.h>
typedef struct {
    uint32_t cards;
    uint8_t chapter, room, item, form;
} InkState;
_Static_assert(sizeof(InkState) == 8, "save record");
bool ink_load(InkState *data);
bool ink_store(const InkState *data);
void ink_choice(InkState *s, bool b);
void ink_render(const InkState *s, uint8_t *dst, bool fault);
#endif
