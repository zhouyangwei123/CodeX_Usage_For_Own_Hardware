#include "paper.h"
#include "protocol.h"
#include <string.h>
#include "startup_raster.h"

enum { ACK_OK, ACK_FORMAT, ACK_ORDER, ACK_CRC, ACK_STORAGE };
enum { ROW_BYTES = 25, KEY_DEBOUNCE_MS = 25, KEY_DOUBLE_MS = 400, BOOT_DISPLAY_MS = 3000 };
enum key_gesture { KEY_IDLE, KEY_FIRST_DOWN, KEY_WAIT_SECOND, KEY_SECOND_DOWN };
_Static_assert(STARTUP_X_BYTE + STARTUP_ROW_BYTES <= ROW_BYTES, "startup width");
_Static_assert(STARTUP_Y + STARTUP_ROWS <= R02_IMAGE_SIZE / ROW_BYTES, "startup height");
_Static_assert(sizeof(startup_raster) == STARTUP_ROW_BYTES * STARTUP_ROWS, "startup asset size");
_Static_assert(R02_STARTUP_TEXT_MAX + 4 <= PROTO_MAX_PAYLOAD, "startup text frame");

static struct {
    uint8_t bitmap[R02_STARTUP_RECORD_SIZE];
    unsigned offset;
    uint32_t crc;
    uint16_t id;
    uint8_t page;
    bool active, show;
} incoming;

static uint8_t pages[R02_STARTUP_PAGE][R02_IMAGE_SIZE], startup[R02_STARTUP_RECORD_SIZE];
static uint8_t refresh_image[R02_IMAGE_SIZE];
static uint32_t page_crc[R02_STARTUP_PAGE + 1], displayed_crc, key_changed, first_release, boot_visible_since;
static uint8_t selected, displayed, present, return_page;
static enum key_gesture key_gesture;
static bool pending, display_fault, key_raw, key_stable, second_candidate, boot_auto, boot_visible;

uint32_t r02_crc32(const uint8_t *bytes, size_t length)
{
    uint32_t crc = UINT32_MAX;
    while (length--) {
        crc ^= *bytes++;
        for (unsigned bit = 0; bit < 8; ++bit)
            crc = (crc >> 1) ^ ((crc & 1u) ? 0xedb88320u : 0u);
    }
    return ~crc;
}

static uint16_t read16(const uint8_t *data)
{
    return (uint16_t)(data[0] | ((unsigned)data[1] << 8));
}

static void write32(uint8_t *data, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) data[i] = (uint8_t)(value >> (8u * i));
}

static uint8_t *page_pixels(uint8_t page)
{
    return page == R02_STARTUP_PAGE ? startup : pages[page];
}

static unsigned transfer_size(uint8_t page)
{
    return page == R02_STARTUP_PAGE ? R02_STARTUP_RECORD_SIZE : R02_IMAGE_SIZE;
}

static void send_status(void)
{
    uint8_t status[8] = {selected, displayed, display_fault, present};
    write32(status + 4, displayed_crc);
    protocol_send(MSG_PAPER_STATUS, status, sizeof(status));
}

static void send_startup_text(void)
{
    uint8_t response[4 + R02_STARTUP_TEXT_MAX];
    uint8_t length = startup[R02_IMAGE_SIZE];
    write32(response, page_crc[R02_STARTUP_PAGE]);
    memcpy(response + 4, startup + R02_IMAGE_SIZE + 1, length);
    protocol_send(MSG_PAPER_STARTUP_TEXT, response, (uint8_t)(4 + length));
}

static void select_page(uint8_t next)
{
    if (selected == next) return;
    selected = next;
    pending = true;
    send_status();
}

static void builtin_startup(void)
{
    memset(startup, 0, sizeof(startup));
    memset(startup, 0xff, R02_IMAGE_SIZE);
    for (unsigned row = 0; row < STARTUP_ROWS; ++row)
        memcpy(startup + (STARTUP_Y + row) * ROW_BYTES + STARTUP_X_BYTE,
               startup_raster + row * STARTUP_ROW_BYTES, STARTUP_ROW_BYTES);
}

void r02_pages_init(void)
{
    selected = R02_STARTUP_PAGE;
    return_page = 0;
    present = 1u << R02_STARTUP_PAGE;
    displayed = 0xffu;
    displayed_crc = key_changed = 0;
    display_fault = key_raw = key_stable = incoming.active = second_candidate = boot_visible = false;
    key_gesture = KEY_IDLE;
    boot_auto = pending = true;
    for (uint8_t page = 0; page < R02_STARTUP_PAGE; ++page) {
        if (page == R02_NOTE_PAGE && r02_memo_load(pages[page]))
            present |= (1u << page);
        else
            memset(pages[page], 0xff, R02_IMAGE_SIZE);
        page_crc[page] = r02_crc32(pages[page], R02_IMAGE_SIZE);
    }
    if (!r02_startup_load(startup) || startup[R02_IMAGE_SIZE] == 0 ||
        startup[R02_IMAGE_SIZE] > R02_STARTUP_TEXT_MAX)
        builtin_startup();
    page_crc[R02_STARTUP_PAGE] = r02_crc32(startup, R02_IMAGE_SIZE);
}

static void single_click(void)
{
    boot_auto = false;
    select_page(selected == R02_STARTUP_PAGE ? return_page : (selected + 1u) % R02_STARTUP_PAGE);
}

static void double_click(void)
{
    boot_auto = false;
    if (selected == R02_STARTUP_PAGE) return;
    return_page = selected;
    select_page(R02_STARTUP_PAGE);
}

void r02_pages_key(bool down, uint32_t tick)
{
    if (key_raw != down) {
        key_raw = down;
        key_changed = tick;
        if (down && key_gesture == KEY_WAIT_SECOND && tick - first_release <= KEY_DOUBLE_MS)
            second_candidate = true;
    }
    if (key_stable != key_raw && tick - key_changed >= KEY_DEBOUNCE_MS) {
        key_stable = key_raw;
        if (key_stable) {
            if (key_gesture == KEY_WAIT_SECOND && second_candidate &&
                key_changed - first_release <= KEY_DOUBLE_MS + KEY_DEBOUNCE_MS) {
                key_gesture = KEY_SECOND_DOWN;
                double_click();
            } else {
                if (key_gesture == KEY_WAIT_SECOND) single_click();
                key_gesture = KEY_FIRST_DOWN;
            }
            second_candidate = false;
        } else if (key_gesture == KEY_FIRST_DOWN) {
            first_release = tick;
            key_gesture = KEY_WAIT_SECOND;
        } else {
            key_gesture = KEY_IDLE;
        }
    }
    if (key_gesture != KEY_WAIT_SECOND) return;

    /* Let an in-window second edge settle. A rejected bounce releases the single. */
    if (!key_raw && tick - key_changed >= KEY_DEBOUNCE_MS) second_candidate = false;
    uint32_t gap = tick - first_release;
    if (gap >= KEY_DOUBLE_MS && (!second_candidate || gap >= KEY_DOUBLE_MS + 2u * KEY_DEBOUNCE_MS)) {
        key_gesture = KEY_IDLE;
        second_candidate = false;
        single_click();
    }
}

static uint8_t begin(const uint8_t *bytes, uint8_t length)
{
    if (length != 8 || bytes[0] > R02_STARTUP_PAGE || bytes[1] > 1 ||
        (bytes[1] && bytes[0] != R02_NOTE_PAGE))
        return ACK_FORMAT;
    incoming.page = bytes[0];
    incoming.show = bytes[1] != 0;
    incoming.id = read16(bytes + 2);
    incoming.crc = read16(bytes + 4) | ((uint32_t)read16(bytes + 6) << 16);
    incoming.offset = 0;
    incoming.active = true;
    return ACK_OK;
}

static uint8_t append(const uint8_t *bytes, uint8_t length)
{
    if (length < 5) return ACK_FORMAT;
    unsigned count = length - 4;
    if (!incoming.active || read16(bytes) != incoming.id ||
        read16(bytes + 2) != incoming.offset || count > transfer_size(incoming.page) - incoming.offset)
        return ACK_ORDER;
    memcpy(incoming.bitmap + incoming.offset, bytes + 4, count);
    incoming.offset += count;
    return ACK_OK;
}

static uint8_t finish(const uint8_t *bytes, uint8_t length)
{
    if (length != 2) return ACK_FORMAT;
    if (!incoming.active || read16(bytes) != incoming.id) return ACK_ORDER;
    incoming.active = false;
    uint8_t page = incoming.page, mask = 1u << page;
    unsigned size = transfer_size(page);
    if (incoming.offset != size) return ACK_ORDER;
    if (r02_crc32(incoming.bitmap, size) != incoming.crc) return ACK_CRC;
    if (page == R02_STARTUP_PAGE) {
        uint8_t text_length = incoming.bitmap[R02_IMAGE_SIZE];
        if (text_length == 0 || text_length > R02_STARTUP_TEXT_MAX) return ACK_FORMAT;
        unsigned padding = R02_IMAGE_SIZE + 1 + text_length;
        memset(incoming.bitmap + padding, 0, size - padding);
    }
    uint8_t *pixels = page_pixels(page);
    bool changed = !(present & mask) || memcmp(incoming.bitmap, pixels, size) != 0;
    if (changed) {
        if (page == R02_NOTE_PAGE && !r02_memo_store(incoming.bitmap)) return ACK_STORAGE;
        if (page == R02_STARTUP_PAGE && !r02_startup_store(incoming.bitmap)) return ACK_STORAGE;
        memcpy(pixels, incoming.bitmap, size);
        page_crc[page] = page == R02_STARTUP_PAGE ? r02_crc32(pixels, R02_IMAGE_SIZE) : incoming.crc;
        present |= mask;
    }
    if (selected == page && (changed || display_fault)) pending = true;
    return ACK_OK;
}

void r02_pages_message(uint8_t type, const uint8_t *bytes, uint8_t length)
{
    uint8_t result;
    uint16_t id = 0;
    switch (type) {
        case MSG_PAPER_QUERY:
            if (length == 0) send_status();
            return;
        case MSG_PAPER_STARTUP_QUERY:
            if (length == 0) send_startup_text();
            return;
        case MSG_PAPER_BEGIN:
            if (length >= 4) id = read16(bytes + 2);
            result = begin(bytes, length);
            break;
        case MSG_PAPER_DATA:
            if (length >= 2) id = read16(bytes);
            result = append(bytes, length);
            break;
        case MSG_PAPER_END:
            if (length >= 2) id = read16(bytes);
            result = finish(bytes, length);
            break;
        default:
            return;
    }
    uint8_t ack[] = {type, result, (uint8_t)id, (uint8_t)(id >> 8),
                     (uint8_t)incoming.offset, (uint8_t)(incoming.offset >> 8)};
    protocol_send(MSG_ACK, ack, sizeof(ack));
    if (type == MSG_PAPER_END && result == ACK_OK) {
        if (incoming.show) {
            boot_auto = false;
            select_page(incoming.page);
        }
        if (incoming.page == R02_STARTUP_PAGE) send_startup_text();
    }
}

void r02_pages_poll(uint32_t tick, void (*idle)(void))
{
    if (boot_auto && displayed == R02_STARTUP_PAGE && !boot_visible) {
        boot_visible = true;
        boot_visible_since = tick;
    }
    if (boot_auto && (present & 1u) && !key_raw && key_gesture == KEY_IDLE &&
        (display_fault || (boot_visible && tick - boot_visible_since >= BOOT_DISPLAY_MS))) {
        boot_auto = false;
        select_page(0);
    }
    if (!pending) return;
    pending = false;
    uint8_t page = selected;
    uint32_t crc = page_crc[page];
    uint8_t *pixels = page_pixels(page);
    if (displayed != 0xffu && !display_fault && memcmp(refresh_image, pixels, sizeof(refresh_image)) == 0) {
        displayed = page;
        displayed_crc = crc;
        send_status();
        return;
    }
    memcpy(refresh_image, pixels, sizeof(refresh_image));
    display_fault = !r02_panel_refresh(refresh_image, idle);
    displayed = display_fault ? 0xffu : page;
    displayed_crc = display_fault ? 0u : crc;
    send_status();
}
