#include "firmware_image.h"
#include <stdio.h>

/* Check the image identity and update bounds selected for the R0.2 build. */
int main(void)
{
    if (NMT_TARGET != 0x04690100u) {
        fprintf(stderr, "R0.2 header has target 0x%08lx, expected 0x04690100\n",
                (unsigned long)NMT_TARGET);
        return 1;
    }
    if (NMT_BOOT_BASE != 0x08000000u || NMT_APP_BASE != 0x08002000u ||
        NMT_APP_LIMIT != 0x08010000u) return 2;
    printf("R0.2 image bounds and target passed\n");
    return 0;
}
