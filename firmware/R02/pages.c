#include "paper.h"
#include "shelf.h"
#include "ink.h"
#include "led.h"
#include "protocol.h"
#include <string.h>
#include "startup_raster.h"
#include "static_qr_raster.h"

enum { ACK_OK, ACK_FORMAT, ACK_ORDER, ACK_CRC, ACK_STORAGE };
enum { ROW_BYTES = 25, KEY_DEBOUNCE_MS = 25, KEY_DOUBLE_MS = 400, KEY_LONG_MS = 2000, KEY_GAME_MS = 5000, KEY_B_MS = 600, BOOT_DISPLAY_MS = 3000 };
enum key_gesture { KEY_IDLE, KEY_FIRST_DOWN, KEY_WAIT_SECOND, KEY_SECOND_DOWN, KEY_LONG_HELD };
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
static uint32_t page_crc[R02_TOTAL_PAGES], displayed_crc, key_changed, pressed_since, first_release, boot_visible_since;
static uint8_t selected, displayed, present, return_page;
static enum key_gesture key_gesture;
static bool pending, display_fault, key_raw, key_stable, second_candidate, boot_auto, boot_visible;
static bool online, reader_mode, startup_return, long_press;
static uint8_t reader_start;
uint8_t r02_pages_take_reader_start(void)
{
    uint8_t request=reader_start;
    reader_start=0;
    return request;
}
static InkState ink;
#define ADVENTURE_PAGE 5u
static uint8_t story_page[R02_IMAGE_SIZE], next_frame[R02_IMAGE_SIZE];
static bool library;
static unsigned library_key;
static bool streamed, have_base, slow, normal_drawing, extended;
static uint8_t action, fast_count;
static uint32_t host_tick, last_tick;
static uint16_t expected;
static void single_click(void);
static void double_click(void);
static uint16_t revision;
static bool restore_page, game, redraw, drawing, save_pending, save_fault, ignore_choice;
static void ink_status(void)
{
    uint8_t packet[] = {1,game,drawing||redraw||normal_drawing,ink.room,ink.chapter,ink.item,ink.form,
                        revision,revision>>8,save_fault,streamed,action,fast_count,display_fault,slow};
    protocol_send(MSG_INK_STATE,packet,extended?sizeof(packet):10);
}
static void switch_game(void)
{
    game=!game; library=game;library_key=0; boot_auto=false; streamed=false; action=0; have_base=false;
    redraw=game;
    pending=!game;
    restore_page=!game;
    ++revision;
    ink_status();
}
static void choose(bool b)
{
    if(!game || drawing || redraw || reader_mode) return;
    if(streamed){
        if(!action){action=b?2:1; ink_status();}
        return;
    }
    if(library){
        if(b && shelf_post())library=false;
        else library_key=b?2:1;
        ++revision;redraw=true;ink_status();return;
    }
    ink_choice(&ink,b);
    ++revision;
    redraw=save_pending=true;
    ink_status();
}
static void ink_control(const uint8_t *bytes,uint8_t length)
{
    host_tick=last_tick;
    if(length==4){
        unsigned op=bytes[0],v=bytes[1];
        uint16_t rev=bytes[2]|((uint16_t)bytes[3]<<8);
        if (op==0 && v==2) extended=true;
        if (op==6 && v<=1) slow=v!=0;
        if (op==5 && rev==revision && v<2 && online && !game && !reader_mode && !normal_drawing &&
            !pending && key_gesture==KEY_IDLE && !key_raw) {
            if(v)double_click();else single_click();
            ++revision;
        }
        if(op==1 && rev==revision && v<2 && key_gesture==KEY_IDLE && !key_raw){
            if(game && !redraw && !drawing && !reader_mode) {
                choose(v!=0);
                return;
            }
        } else if((op==4 || op==7) && v<2 && game!=(v!=0) && rev==revision && key_gesture==KEY_IDLE &&
                  !key_raw && !drawing && !redraw && !reader_mode && online){
            switch_game();
            if(op==4)library=false;
            return;
        } else if((op==2 && v>0 && v<=5 && v!=ink.item) ||
                  (op==3 && v<=2 && v>ink.form)){
            if(op==2) ink.item=v; else ink.form=v;
            save_pending=true;
            if(game && !streamed && !library && !ink.room)redraw=true;
        }
    }
    ink_status();
}

void r02_static_decode(uint8_t *bitmap)
{
    const uint8_t *src = static_qr_raster;
    while (src < static_qr_raster + sizeof(static_qr_raster)) {
        uint8_t control = *src++;
        size_t count = (control & 0x7fu) + 1u;
        if (control & 0x80u) {
            memset(bitmap, *src++, count);
        } else {
            memcpy(bitmap, src, count);
            src += count;
        }
        bitmap += count;
    }
}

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
    restore_page=game=redraw=drawing=save_pending=save_fault=ignore_choice=false;
    reader_start=0;
    library=false;
    extended=streamed=have_base=normal_drawing=slow=false;
    fast_count=action=0;host_tick=last_tick=0;
    revision=0;
    if (!ink_load(&ink) || ink.chapter>=8 || ink.room>41 || ink.item>5 || ink.form>2)
        memset(&ink,0,sizeof(ink));
    selected = R02_STARTUP_PAGE;
    return_page = 0;
    present = (1u << R02_STARTUP_PAGE) | (1u << R02_STATIC_PAGE);
    displayed = 0xffu;
    displayed_crc = key_changed = 0;
    display_fault = key_raw = key_stable = incoming.active = second_candidate = boot_visible = false;
    key_gesture = KEY_IDLE;
    online = reader_mode = startup_return = long_press = false;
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
    r02_static_decode(refresh_image);
    page_crc[R02_STATIC_PAGE] = r02_crc32(refresh_image, R02_IMAGE_SIZE);
}

void r02_pages_set_online(bool connected)
{
    online = connected;
    if (!online) { startup_return=false; extended=false; if(streamed) switch_game(); }
}

void r02_pages_set_reader(bool enabled) { if(enabled)shelf_close(); reader_mode = enabled; }

static bool live_pages(void) { return online && (present & 3u) != 0; }

static void single_click(void)
{
    if (reader_mode) return;
    boot_auto = false;
    if (online && selected == R02_STARTUP_PAGE && startup_return) {
        startup_return = false;
        select_page(return_page);
        return;
    }
    static const uint8_t online_order[] = {0, 1, R02_NOTE_PAGE, R02_STATIC_PAGE};
    static const uint8_t offline_order[] = {R02_STARTUP_PAGE, R02_STATIC_PAGE, R02_NOTE_PAGE};
    bool live = live_pages();
    const uint8_t *order = live ? online_order : offline_order;
    unsigned count = live ? sizeof(online_order) : sizeof(offline_order);
    unsigned next = 0;
    for (unsigned i = 0; i < count; ++i)
        if (order[i] == selected) next = (i + 1) % count;
    for (unsigned i = 0; i < count; ++i) {
        uint8_t page = order[(next + i) % count];
        if (present & (1u << page)) {
            select_page(page);
            return;
        }
    }
}

static void double_click(void)
{
    if (reader_mode) return;
    if (!online) {
        single_click();
        return;
    }
    boot_auto = false;
    if (selected == R02_STARTUP_PAGE) return;
    return_page = selected;
    startup_return = true;
    select_page(R02_STARTUP_PAGE);
}

bool r02_pages_take_long_press(void)
{
    bool event = long_press;
    long_press = false;
    return event;
}

void r02_pages_resume(void)
{
    incoming.active = false;
    have_base=false; redraw=game;library_key=0;
    displayed = 0xffu;
    displayed_crc = 0;
    boot_auto = false;
    pending = true;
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
            pressed_since = key_changed;
            ignore_choice = drawing || redraw;
            if (key_gesture == KEY_WAIT_SECOND && second_candidate &&
                key_changed - first_release <= KEY_DOUBLE_MS + KEY_DEBOUNCE_MS) {
                key_gesture = KEY_SECOND_DOWN;
            } else {
                if (key_gesture == KEY_WAIT_SECOND) single_click();
                key_gesture = KEY_FIRST_DOWN;
            }
            second_candidate = false;
        } else if ((key_gesture == KEY_FIRST_DOWN || key_gesture == KEY_SECOND_DOWN) &&
                   key_changed - pressed_since >= KEY_LONG_MS) {
            if (!reader_mode && key_changed - pressed_since >= KEY_GAME_MS) switch_game();
            else if (reader_mode) long_press = true; /* exit only; CDC entry is host-only */
            key_gesture = KEY_IDLE;
        } else if (game && key_gesture == KEY_FIRST_DOWN) {
            if(!ignore_choice) choose(key_changed - pressed_since >= KEY_B_MS);
            key_gesture = KEY_IDLE;
        } else if (key_gesture == KEY_FIRST_DOWN) {
            first_release = tick;
            key_gesture = KEY_WAIT_SECOND;
        } else {
            if (key_gesture == KEY_SECOND_DOWN) double_click();
            key_gesture = KEY_IDLE;
        }
    }
    if (key_raw && key_stable && (key_gesture == KEY_FIRST_DOWN || key_gesture == KEY_SECOND_DOWN) &&
        tick - pressed_since >= (reader_mode ? KEY_LONG_MS : KEY_GAME_MS)) {
        key_gesture = KEY_LONG_HELD;
        if(reader_mode) long_press=true;
        else switch_game();
    }
    uint32_t held=(key_raw && key_stable)?tick-pressed_since:0;
    r02_led_hold(held>=KEY_LONG_MS ? 2 : (game && held>=KEY_B_MS ? 1 : 0));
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
    if (length==10 && bytes[0]==ADVENTURE_PAGE && bytes[1]==0){
        expected=read16(bytes+8);
        if(!online||reader_mode||drawing||redraw||normal_drawing||expected!=revision)return ACK_ORDER;
    } else if (length != 8 || bytes[0] > R02_STARTUP_PAGE || bytes[1] > 1 ||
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
    if(page==ADVENTURE_PAGE){
        if(!online || drawing || redraw || normal_drawing || reader_mode || expected!=revision)return ACK_ORDER;
        if(!streamed) have_base=false;
        memcpy(story_page,incoming.bitmap,R02_IMAGE_SIZE);
        boot_auto=false; action=0;
        library=false;game=streamed=redraw=extended=true;
        host_tick=last_tick;
        ++revision;
        return ACK_OK;
    }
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
        case MSG_SHELF:
            shelf_request(bytes,length,library || reader_mode);
            return;
        case MSG_READER_ENTER: {
            /* Only explicit host commands can initiate CDC -> MSC. T is a
             * time-limited, media-isolated USB enumeration check. */
            uint8_t reply[2]={MSG_READER_ENTER, ACK_FORMAT};
            if(length==8 && memcmp(bytes,"R02MSC0",7)==0 && (bytes[7]=='1'||bytes[7]=='T'||bytes[7]=='L')){
                reply[1]=ACK_ORDER;
                if(online && !reader_mode && !reader_start && !key_raw && key_gesture==KEY_IDLE &&
                   !drawing && !save_pending && !incoming.active){
                    reader_start=bytes[7]=='T'?2u:bytes[7]=='L'?3u:1u;
                    reply[1]=ACK_OK;
                }
            }
            protocol_send(MSG_ACK,reply,2);
            return;
        }
        case MSG_INK_CTRL:
            ink_control(bytes,length);
            return;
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
        if (incoming.show && !game && !restore_page) {
            boot_auto = false;
            select_page(incoming.page);
        }
        if (incoming.page == R02_STARTUP_PAGE) send_startup_text();
        if (incoming.page == ADVENTURE_PAGE) ink_status();
    }
}

void r02_pages_poll(uint32_t tick, void (*idle)(void))
{
    last_tick=tick;
    shelf_tick();
    if(streamed && tick-host_tick>20000u) switch_game();
    if(save_pending){
        save_fault=!ink_store(&ink);
        save_pending=false;
        if(!game) ink_status();
    }
    if(game){
        if(redraw){
            drawing=true; redraw=false;
            if(streamed)memcpy(next_frame,story_page,R02_IMAGE_SIZE);
            else {
                if(library && !shelf_draw(library_key,next_frame))library=false;
                if(!library)ink_render(&ink,next_frame,save_fault);
            }
            if(!have_base || display_fault || memcmp(next_frame,refresh_image,R02_IMAGE_SIZE)){
                bool partial=have_base && !slow && fast_count<7 && !display_fault;
                bool ok=partial && r02_panel_fast(next_frame,refresh_image,idle);
                if(ok)fast_count++;
                else {
                    if(partial)slow=true;
                    fast_count=0;
                    ok=r02_panel_refresh(next_frame,idle);
                }
                display_fault=!ok;
                have_base=ok && game;
                if(have_base)memcpy(refresh_image,next_frame,R02_IMAGE_SIZE);
            }
            drawing=false;
            ink_status();
        }
        return;
    }
    if (boot_auto && displayed == R02_STARTUP_PAGE && !boot_visible) {
        boot_visible = true;
        boot_visible_since = tick;
    }
    if (boot_auto && online && (present & 1u) && !key_raw && key_gesture == KEY_IDLE &&
        (display_fault || (boot_visible && tick - boot_visible_since >= BOOT_DISPLAY_MS))) {
        boot_auto = false;
        select_page(0);
    }
    if (!pending) return;
    pending = false;
    uint8_t page = selected;
    uint32_t crc = page_crc[page];
    const uint8_t *pixels = page == R02_STATIC_PAGE ? NULL : page_pixels(page);
    if (!restore_page && displayed != 0xffu && !display_fault && displayed_crc == crc &&
        (!pixels || memcmp(refresh_image, pixels, sizeof(refresh_image)) == 0)) {
        displayed = page;
        displayed_crc = crc;
        send_status();
        return;
    }
    restore_page=false;
    if (pixels) memcpy(refresh_image, pixels, sizeof(refresh_image));
    else r02_static_decode(refresh_image);
    normal_drawing=true;
    display_fault = !r02_panel_refresh(refresh_image, idle);
    normal_drawing=false;
    displayed = display_fault ? 0xffu : page;
    displayed_crc = display_fault ? 0u : crc;
    send_status();
}
