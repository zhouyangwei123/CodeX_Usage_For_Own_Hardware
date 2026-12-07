#include "reader_ui.h"
#include "paper.h"
#include <string.h>

/* 5x7 bitmap glyphs, top row in bit zero of each column. */
static const uint8_t letters[][5] = {
    {0x7e,0x11,0x11,0x11,0x7e}, {0x7f,0x49,0x49,0x49,0x36},
    {0x3e,0x41,0x41,0x41,0x22}, {0x7f,0x41,0x41,0x22,0x1c},
    {0x7f,0x49,0x49,0x49,0x41}, {0x7f,0x09,0x09,0x09,0x01},
    {0x3e,0x41,0x49,0x49,0x7a}, {0x7f,0x08,0x08,0x08,0x7f},
    {0x41,0x41,0x7f,0x41,0x41}, {0x20,0x40,0x41,0x3f,0x01},
    {0x7f,0x08,0x14,0x22,0x41}, {0x7f,0x40,0x40,0x40,0x40},
    {0x7f,0x02,0x0c,0x02,0x7f}, {0x7f,0x04,0x08,0x10,0x7f},
    {0x3e,0x41,0x41,0x41,0x3e}, {0x7f,0x09,0x09,0x09,0x06},
    {0x3e,0x41,0x51,0x21,0x5e}, {0x7f,0x09,0x19,0x29,0x46},
    {0x46,0x49,0x49,0x49,0x31}, {0x01,0x01,0x7f,0x01,0x01},
    {0x3f,0x40,0x40,0x40,0x3f}, {0x0f,0x30,0x40,0x30,0x0f},
    {0x3f,0x40,0x38,0x40,0x3f}, {0x63,0x14,0x08,0x14,0x63},
    {0x03,0x04,0x78,0x04,0x03}, {0x61,0x51,0x49,0x45,0x43},
};

static const uint8_t digits[][5] = {
    {0x3e,0x51,0x49,0x45,0x3e}, {0x00,0x42,0x7f,0x40,0x00},
    {0x42,0x61,0x51,0x49,0x46}, {0x21,0x41,0x45,0x4b,0x31},
    {0x18,0x14,0x12,0x7f,0x10}, {0x27,0x45,0x45,0x45,0x39},
    {0x3c,0x4a,0x49,0x49,0x30}, {0x01,0x71,0x09,0x05,0x03},
    {0x36,0x49,0x49,0x49,0x36}, {0x06,0x49,0x49,0x29,0x1e},
};

static uint8_t column(char c, unsigned x)
{
    if (c >= 'A' && c <= 'Z') return letters[c - 'A'][x];
    if (c >= '0' && c <= '9') return digits[c - '0'][x];
    if (c == '.' && (x == 2 || x == 3)) return 0x60;
    if (c == '-' && x > 0 && x < 4) return 8;
    return 0;
}

static void text(uint8_t *bitmap, const char *str, unsigned y, unsigned scale, bool invert, bool bold)
{
    unsigned width = (6u * strlen(str) - 1u) * scale + bold;
    unsigned start = width < 200u ? (200u - width) / 2u : 0u;
    for (unsigned i = 0; str[i]; ++i)
        for (unsigned x = 0; x < 5; ++x) {
            uint8_t data = column(str[i], x);
            for (unsigned row = 0; row < 7; ++row) {
                if (!(data & (1u << row))) continue;
                for (unsigned dy = 0; dy < scale; ++dy)
                    for (unsigned dx = 0; dx < scale + bold; ++dx) {
                        unsigned px = start + (i * 6 + x) * scale + dx;
                        unsigned py = y + row * scale + dy;
                        if (px >= 200u || py >= 200u) continue;
                        uint8_t *pixel = bitmap + py * 25u + px / 8;
                        uint8_t mask = 0x80u >> (px % 8);
                        if (invert) *pixel |= mask;
                        else *pixel &= (uint8_t)~mask;
                    }
            }
        }
}

static void quantity(char *line, const char *label, uint64_t bytes)
{
    static const char units[] = " KMGTPE";
    uint64_t divisor = 1;
    unsigned unit = 0;
    while (unit + 1 < sizeof(units) - 1 && bytes / divisor >= 1000u) {
        divisor *= 1000u;
        ++unit;
    }
    uint32_t whole = (uint32_t)(bytes / divisor);
    char num[3];
    unsigned count = 0;
    do {
        num[count++] = '0' + whole % 10;
        whole /= 10;
    } while (whole);
    while (*label) *line++ = *label++;
    *line++ = ' ';
    *line++ = ' ';
    while (count) *line++ = num[--count];
    if (unit) {
        *line++ = '.';
        *line++ = '0' + (bytes % divisor) / (divisor / 10);
    }
    *line++ = ' ';
    if (unit) *line++ = units[unit];
    *line++ = 'B';
    *line = '\0';
}

static void fill_rect(uint8_t *bitmap, unsigned x, unsigned y, unsigned width, unsigned height, bool black)
{
    for (unsigned row = y; row < y + height && row < 200u; ++row)
        for (unsigned col = x; col < x + width && col < 200u; ++col) {
            uint8_t *pixel = bitmap + row * 25u + col / 8u;
            uint8_t mask = 0x80u >> (col % 8u);
            if (black) *pixel &= (uint8_t)~mask;
            else *pixel |= mask;
        }
}

void r02_reader_ui_render(const r02_reader_status *status, uint8_t *bitmap)
{
    static const char *const states[] = {"READY", "NO CARD", "EJECTED", "CARD ERR"};
    memset(bitmap, 0xff, R02_IMAGE_SIZE);
    memset(bitmap, 0, 30u * 25u);
    text(bitmap, "TF CARD READER", 8, 2, true, true);
    text(bitmap, states[status->state], 43, 3, false, true);
    char line[17];
    if (status->card.sectors) {
        quantity(line, "SIZE", status->card.sectors * R02_SECTOR_SIZE);
        text(bitmap, line, 77, 2, false, true);
        const char *type = !status->card.block_addressed ? "SDSC" :
                           status->card.sectors > 0x04000000u ? "SDXC" : "SDHC";
        fill_rect(bitmap, 70, 97, 60, 20, true);
        text(bitmap, type, 100, 2, true, true);
    } else {
        text(bitmap, "SIZE  --", 85, 2, false, true);
    }
    memset(bitmap + 122u * 25u + 2u, 0, 21u);
    memset(bitmap + 123u * 25u + 2u, 0, 21u);
    quantity(line, "READ", status->read_bytes);
    text(bitmap, line, 131, 2, false, true);
    quantity(line, "WRITE", status->written_bytes);
    text(bitmap, line, 151, 2, false, true);
    text(bitmap, "HOLD KEY 2S EXIT", 179, 2, false, true);
}
