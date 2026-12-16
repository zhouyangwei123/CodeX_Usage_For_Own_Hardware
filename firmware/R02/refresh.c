#include "paper.h"
#include <string.h>

enum { CLEAN_INTERVAL_MS = 60u * 60u * 1000u };

uint8_t r02_previous_frame[R02_IMAGE_SIZE], r02_next_frame[R02_IMAGE_SIZE];

bool r02_status_draw(bool same_page, uint32_t tick, void (*idle)(void))
{
    static uint32_t last_full;
    /* No periodic wake-up on a static image. A page or mode change always
     * establishes a fresh base, even if the bitmaps happen to be identical. */
    if (same_page && !memcmp(r02_next_frame, r02_previous_frame, R02_IMAGE_SIZE))
        return true;

    bool partial = same_page && tick - last_full < CLEAN_INTERVAL_MS;
    if (!partial || !r02_panel_fast(r02_next_frame, r02_previous_frame, idle)) {
        /* A failed differential drive leaves the physical image uncertain. */
        if (!r02_panel_refresh(r02_next_frame, idle)) return false;
        last_full = tick;
    }
    memcpy(r02_previous_frame, r02_next_frame, R02_IMAGE_SIZE);
    return true;
}
