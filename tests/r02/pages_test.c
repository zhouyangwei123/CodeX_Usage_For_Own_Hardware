#include "paper.h"
#include "protocol.h"
#include <assert.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

static uint8_t image[R02_STARTUP_RECORD_SIZE], saved[R02_IMAGE_SIZE], startup_record[R02_STARTUP_RECORD_SIZE];
static uint8_t shown_bitmap[R02_IMAGE_SIZE], frame[PROTO_MAX_PAYLOAD], last_ack[6], type, frame_length;
static bool has_note, has_startup, fail_save;
static int draws, saves, startup_saves;

bool r02_memo_load(uint8_t *data)
{
    if (has_note) memcpy(data, saved, sizeof(saved));
    return has_note;
}

bool r02_memo_store(const uint8_t *data)
{
    if (fail_save) return false;
    memcpy(saved, data, sizeof(saved));
    has_note = true;
    ++saves;
    return true;
}

bool r02_startup_load(uint8_t *data)
{
    if (has_startup) memcpy(data, startup_record, sizeof(startup_record));
    return has_startup;
}

bool r02_startup_store(const uint8_t *data)
{
    if (fail_save) return false;
    memcpy(startup_record, data, sizeof(startup_record));
    has_startup = true;
    ++startup_saves;
    return true;
}

bool r02_panel_refresh(const uint8_t *data, void (*idle)(void))
{
    memcpy(shown_bitmap, data, sizeof(shown_bitmap));
    idle();
    ++draws;
    return true;
}

uint8_t protocol_send(uint8_t message, const uint8_t *payload, uint8_t length)
{
    assert(length <= sizeof(frame));
    memcpy(frame, payload, length);
    if (message == MSG_ACK) memcpy(last_ack, payload, sizeof(last_ack));
    type = message;
    frame_length = length;
    return 1;
}

static void idle(void) { }

static void put16(uint8_t *bytes, unsigned value)
{
    bytes[0] = value;
    bytes[1] = value >> 8;
}

static void put32(uint8_t *bytes, uint32_t value)
{
    put16(bytes, value);
    put16(bytes + 2, value >> 16);
}

static uint8_t send_image(uint8_t page, uint8_t flags, uint32_t crc, unsigned size)
{
    uint8_t begin[] = {page, flags, 0x12, 0x34, 0, 0, 0, 0};
    put32(begin + 4, crc);
    r02_pages_message(MSG_PAPER_BEGIN, begin, sizeof(begin));
    assert(type == MSG_ACK && frame[1] == 0);
    for (unsigned offset = 0; offset < size;) {
        uint8_t block[PROTO_MAX_PAYLOAD] = {0x12, 0x34};
        unsigned take = size - offset;
        if (take > sizeof(block) - 4) take = sizeof(block) - 4;
        put16(block + 2, offset);
        memcpy(block + 4, image + offset, take);
        r02_pages_message(MSG_PAPER_DATA, block, take + 4);
        assert(type == MSG_ACK && frame[1] == 0);
        offset += take;
        assert((unsigned)(frame[4] | (frame[5] << 8)) == offset);
    }
    r02_pages_message(MSG_PAPER_END, begin + 2, 2);
    assert(last_ack[0] == MSG_PAPER_END);
    return last_ack[1];
}

static void expect_status(uint8_t selected, uint8_t shown, uint8_t present)
{
    r02_pages_message(MSG_PAPER_QUERY, NULL, 0);
    assert(type == MSG_PAPER_STATUS && frame[0] == selected &&
           frame[1] == shown && frame[2] == 0 && frame[3] == present);
}

static void click(uint32_t tick)
{
    r02_pages_key(true, tick);
    r02_pages_key(true, tick + 30u);
    r02_pages_key(false, tick + 55u);
    r02_pages_key(false, tick + 85u);
}

static void single(uint32_t tick)
{
    click(tick);
    r02_pages_key(false, tick + 485u);
    r02_pages_poll(tick + 485u, idle);
}

static void expect_startup_text(const char *text)
{
    r02_pages_message(MSG_PAPER_STARTUP_QUERY, NULL, 0);
    size_t length = strlen(text);
    assert(type == MSG_PAPER_STARTUP_TEXT && frame_length == 4 + length &&
           memcmp(frame + 4, text, length) == 0);
}

int main(int argc, char **argv)
{
    memset(image, 0xaa, sizeof(image));
    uint32_t crc = r02_crc32(image, R02_IMAGE_SIZE);
    assert(r02_crc32((const uint8_t *)"123456789", 9) == 0xcbf43926u);
    r02_pages_init();
    r02_pages_poll(0, idle);
    r02_pages_poll(1, idle);
    expect_status(3, 3, 8);
    expect_startup_text("");
    if (argc > 1) {
        FILE *out = fopen(argv[1], "wb");
        assert(out != NULL);
        assert(fwrite(shown_bitmap, 1, sizeof(shown_bitmap), out) == sizeof(shown_bitmap));
        assert(fclose(out) == 0);
    }
    assert(draws == 1);
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE - 1) != 0);
    assert(send_image(0, 0, crc ^ 1u, R02_IMAGE_SIZE) != 0);
    r02_pages_poll(500, idle);
    assert(draws == 1);
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_poll(3000, idle);
    expect_status(3, 3, 9);
    r02_pages_poll(3001, idle);
    assert(draws == 2);
    expect_status(0, 0, 9);
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_poll(3100, idle);
    assert(draws == 2);

    r02_pages_key(true, 3200);
    r02_pages_key(false, 3209);
    r02_pages_key(false, 3240);
    expect_status(0, 0, 9);
    single(3400);
    expect_status(1, 1, 9);
    click(4000);
    r02_pages_poll(4110, idle);
    expect_status(1, 1, 9);
    click(4150);
    r02_pages_poll(4250, idle);
    expect_status(3, 3, 9);
    single(4500);
    expect_status(1, 1, 9);

    fail_save = true;
    assert(send_image(2, 1, crc, R02_IMAGE_SIZE) != 0);
    expect_status(1, 1, 9);
    fail_save = false;
    assert(send_image(2, 1, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_poll(5100, idle);
    expect_status(2, 2, 13);
    assert(saves == 1);
    memset(image + R02_IMAGE_SIZE, 0, sizeof(image) - R02_IMAGE_SIZE);
    const char startup_text[] = "A custom card";
    image[R02_IMAGE_SIZE] = 121;
    assert(send_image(3, 0, r02_crc32(image, sizeof(image)), sizeof(image)) != 0);
    image[R02_IMAGE_SIZE] = sizeof(startup_text) - 1;
    memcpy(image + R02_IMAGE_SIZE + 1, startup_text, sizeof(startup_text) - 1);
    uint32_t startup_crc = r02_crc32(image, sizeof(image));
    fail_save = true;
    assert(send_image(3, 0, startup_crc, sizeof(image)) == 4);
    assert(startup_saves == 0 && saves == 1);
    expect_startup_text("");
    fail_save = false;
    assert(send_image(3, 0, startup_crc, sizeof(image)) == 0);
    expect_startup_text(startup_text);
    assert(send_image(3, 0, startup_crc, sizeof(image)) == 0);
    assert(startup_saves == 1 && saves == 1);

    r02_pages_init();
    r02_pages_poll(0, idle);
    expect_status(3, 3, 12);
    expect_startup_text(startup_text);
    assert(memcmp(shown_bitmap, image, R02_IMAGE_SIZE) == 0);
    single(100);
    expect_status(0, 0, 12);
    assert(send_image(2, 0, crc, R02_IMAGE_SIZE) == 0);
    assert(saves == 1);

    /* A long first press must not spend the gap reserved for the second press. */
    r02_pages_key(true, 1000);
    r02_pages_key(true, 1025);
    r02_pages_key(true, 1350);
    r02_pages_message(MSG_PAPER_QUERY, NULL, 0);
    assert(frame[0] == 0 && "the held key was dispatched as a single before release");
    r02_pages_key(false, 1390);
    r02_pages_key(false, 1415);
    click(1580);
    r02_pages_poll(1680, idle);
    expect_status(3, 3, 12);

    single(1800);
    expect_status(0, 0, 12);
    /* The second falling edge arrives before the deadline. Its contact bounces
     * across the deadline and settles afterwards. No intermediate page is selected. */
    click(2400);
    r02_pages_key(true, 2878);
    r02_pages_key(false, 2882);
    r02_pages_key(false, 2885);
    r02_pages_poll(2885, idle);
    expect_status(0, 0, 12);
    r02_pages_key(true, 2888);
    r02_pages_key(true, 2913);
    r02_pages_poll(2913, idle);
    expect_status(3, 3, 12);
    r02_pages_key(false, 2940);
    r02_pages_key(false, 2965);
    r02_pages_key(false, 3400);
    r02_pages_poll(3400, idle);
    expect_status(3, 3, 12);

    single(3500);
    expect_status(0, 0, 12);
    click(4100);
    r02_pages_key(true, 4578);
    r02_pages_key(false, 4582);
    r02_pages_key(false, 4607);
    r02_pages_poll(4607, idle);
    expect_status(1, 1, 12);
    single(4700);
    expect_status(2, 2, 12);

    r02_pages_init();
    r02_pages_poll(UINT32_MAX - 1000u, idle);
    single(UINT32_MAX - 650u);
    expect_status(0, 0, 12);
    click(UINT32_MAX - 100u);
    click(200);
    r02_pages_poll(300, idle);
    expect_status(3, 3, 12);
    puts("PASS release-based double-click gap, boundary debounce, consumed release, and tick wrap");
    puts("PASS boot hold, double-click recall, single-click return, transfer CRC, startup text and note restore");
    return 0;
}
