#include "reader.h"
#include "reader_ui.h"
#include "usb_msc.h"
#include "paper.h"
#include "led.h"

enum { DETECT_MS = 50, IO_QUIET_MS = 2000, SCREEN_INTERVAL_MS = 5000 };

static r02_reader_status status;
static bool probe_only;
void r02_reader_probe(bool enabled) { probe_only=enabled; }
static uint32_t changed_at, last_io, last_refresh, shown_crc;
static bool raw_inserted, inserted, attention, prevent_removal, shown, screen_dirty;
static void (*screen_idle)(void);

const r02_reader_status *r02_reader_get_status(void) { return &status; }
bool r02_reader_prevented(void) { return prevent_removal; }
void r02_reader_prevent(bool prevent) { prevent_removal = prevent; }

bool r02_reader_take_attention(void)
{
    bool pending = attention;
    attention = false;
    return pending;
}

static bool open_card(void (*idle)(void))
{
    status.card = (r02_sd_info){0};
    status.state = r02_sd_open(&status.card, idle) ? R02_READER_READY : R02_READER_ERROR;
    screen_dirty = true;
    return status.state == R02_READER_READY;
}

static void detect_card(bool leaving, void (*idle)(void))
{
    uint32_t tick = r02_reader_now();
    bool sample = !probe_only && r02_sd_inserted();
    if (sample != raw_inserted) {
        raw_inserted = sample;
        changed_at = tick;
    }
    if (sample == inserted || tick - changed_at < DETECT_MS) return;
    if (sample && (leaving || r02_msc_busy())) return;
    inserted = sample;
    attention = true;
    prevent_removal = false;
    if (inserted) {
        open_card(idle);
    } else {
        r02_sd_off();
        status.card = (r02_sd_info){0};
        status.state = R02_READER_NO_CARD;
        screen_dirty = true;
    }
}

bool r02_reader_start(void (*idle)(void))
{
    if (status.state == R02_READER_READY) return true;
    if (!inserted || !r02_sd_inserted()) return false;
    return open_card(idle);
}

bool r02_reader_eject(void)
{
    if (status.state == R02_READER_EJECTED || status.state == R02_READER_NO_CARD) return true;
    if (status.state == R02_READER_READY && !r02_sd_sync()) {
        r02_reader_io_error();
        return false;
    }
    r02_sd_off();
    status.state = R02_READER_EJECTED;
    screen_dirty = true;
    return true;
}

void r02_reader_io_error(void)
{
    r02_sd_off();
    status.state = R02_READER_ERROR;
    screen_dirty = true;
}

void r02_reader_activity(void) { last_io = r02_reader_now(); }

void r02_reader_count(unsigned blocks, bool write)
{
    uint64_t bytes = blocks * R02_SECTOR_SIZE;
    if (write) status.written_bytes += bytes;
    else status.read_bytes += bytes;
    if (blocks) screen_dirty = true;
    r02_reader_activity();
}

static void screen_service(void)
{
    screen_idle();
    /* Control/reset events continue during BUSY. A received CBW stays queued. */
    r02_msc_poll(screen_idle);
}

static void display(uint32_t crc, void (*idle)(void))
{
    screen_idle = idle;
    shown = r02_status_draw(shown, r02_reader_now(), screen_service);
    if (shown) shown_crc = crc;
    screen_dirty = !shown;
    last_refresh = r02_reader_now();
}

static void update_led(void)
{
    if (status.state == R02_READER_NO_CARD || status.state == R02_READER_ERROR)
        r02_led_reader(R02_LED_READER_WARNING);
    else if (r02_msc_busy()) r02_led_reader(R02_LED_READER_ACTIVE);
    else r02_led_reader(R02_LED_READER_IDLE);
}

void r02_reader_enter(void (*idle)(void))
{
    r02_msc_begin();
    status = (r02_reader_status){.state = R02_READER_NO_CARD};
    attention = prevent_removal = inserted = shown = false;
    raw_inserted = !probe_only && r02_sd_inserted();
    changed_at = r02_reader_now();
    /* Settle the physical switch and initialize the card ahead of enumeration. */
    while (raw_inserted && r02_reader_now() - changed_at < DETECT_MS) {
        idle();
        detect_card(false, idle);
    }
    detect_card(false, idle);
    attention = false;
    update_led();
    r02_reader_ui_render(&status, r02_next_frame);
    display(r02_crc32(r02_next_frame, sizeof(r02_next_frame)), idle);
    r02_reader_activity();
}

void r02_reader_leave(void)
{
    r02_sd_off();
    probe_only=false;
    r02_led_reader(R02_LED_READER_OFF);
}

void r02_reader_poll(bool leaving, void (*idle)(void))
{
    detect_card(leaving, idle);
    r02_msc_poll(idle);
    update_led();
    uint32_t tick = r02_reader_now();
    if (leaving || !screen_dirty || r02_msc_busy() || tick - last_io < IO_QUIET_MS ||
        tick - last_refresh < SCREEN_INTERVAL_MS) return;
    r02_reader_ui_render(&status, r02_next_frame);
    uint32_t crc = r02_crc32(r02_next_frame, sizeof(r02_next_frame));
    if (shown && crc == shown_crc) {
        screen_dirty = false;
    } else if (r02_msc_hold_if_idle()) {
        display(crc, idle);
        r02_msc_release();
    }
}
