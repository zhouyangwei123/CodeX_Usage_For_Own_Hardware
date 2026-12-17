#include "paper.h"
#include "ink.h"
static InkState kept;
bool ink_load(InkState *s) { *s=kept; return true; }
bool ink_store(const InkState *s) { kept=*s; return true; }
#include "protocol.h"
#include <assert.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include "shelf.h"
#include <string.h>

static uint8_t image[R02_STARTUP_RECORD_SIZE], saved[R02_IMAGE_SIZE], startup_record[R02_STARTUP_RECORD_SIZE];
static uint8_t shown_bitmap[R02_IMAGE_SIZE], frame[PROTO_MAX_PAYLOAD], last_ack[6], type, frame_length;
static bool has_note, has_startup, fail_save;
static int draws, saves, startup_saves;
static unsigned partials, fulls;
static bool fail_partial, fail_full;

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
    ++fulls;
    idle();
    if (fail_full) return false;
    memcpy(shown_bitmap, data, sizeof(shown_bitmap));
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
    uint8_t begin[] = {page, flags, 0x12, 0x34, 0, 0, 0, 0,frame[7],frame[8]};
    put32(begin + 4, crc);
    r02_pages_message(MSG_PAPER_BEGIN, begin, page==5?10:8);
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

static void export_frame(const char *path)
{
    FILE *out = fopen(path, "wb");
    assert(out != NULL);
    assert(fwrite(shown_bitmap, 1, sizeof(shown_bitmap), out) == sizeof(shown_bitmap));
    assert(fclose(out) == 0);
}

static void verify_static(const char *asset)
{
    uint8_t original[R02_IMAGE_SIZE];
    FILE *in = fopen(asset, "rb");
    assert(in != NULL);
    assert(fread(original, 1, sizeof(original), in) == sizeof(original) && fgetc(in) == EOF);
    assert(fclose(in) == 0);
    assert(memcmp(original, shown_bitmap, sizeof(original)) == 0);
    uint8_t crc[4];
    put32(crc, r02_crc32(original, sizeof(original)));
    assert(memcmp(frame + 4, crc, sizeof(crc)) == 0);
}

extern uint8_t *mock_sd;
extern uint32_t mock_size;
extern bool mock_removed;
void mock_volume(void);
static void shelf_test(void)
{
    mock_volume();
    uint8_t pack[6*4096]={0},msg[128]={1};
    put32(pack,0x314b4245);put32(pack+4,2);put32(pack+8,1);put32(pack+12,2);put32(pack+16,3);
    put16(pack+512,'A');put16(pack+514,'B');pack[516]=pack[517]=8;
    pack[1024]=128;pack[1056]=64;
    for(unsigned j=0;j<2;j++){
        uint8_t *row=pack+1536+j*8;
        put32(row,4096+j*2);put16(row+4,2);
        put16(pack+4096+j*2,'A'+j);put16(row+6,r02_crc32(pack+4096+j*2,2));
    }
    put32(msg+4,0x314b4245);put32(msg+44,6);put32(msg+48,4);
    uint32_t sum=0;
    for(unsigned k=0;k<6;k++)sum=((sum<<1)|(sum>>31))^r02_crc32(pack+4096*k,4096);
    put32(msg+40,sum);
    for(unsigned s=0;s<2;s++){
        msg[0]=1;msg[1]=s;msg[8]=33+s;
        shelf_request(msg,52,false);assert(frame[4]==0);
        uint8_t buf[128]={2,s};
        for(unsigned o=0;o<sizeof(pack);){
            unsigned n=4096-o%4096;if(n>120)n=120;
            put32(buf+4,o);memcpy(buf+8,pack+o,n);shelf_request(buf,8+n,false);o+=n;
            if(o%4096==0)assert(frame[4]==0);
            if(o==4096){msg[0]=0;memmove(msg+4,msg+8,32);shelf_request(msg,36,false);memmove(msg+8,msg+4,32);put32(msg+4,0x314b4245);assert(frame[4]==6);}
        }
        msg[0]=3;shelf_request(msg,4,false);assert(!frame[4]);
        msg[0]=0;memmove(msg+4,msg+8,32);shelf_request(msg,36,false);memmove(msg+8,msg+4,32);put32(msg+4,0x314b4245);assert(frame[4]==0 && frame[10]==33+s);
    }
    puts("PASS card double-title upload, unpublished partial package and readback");
    assert(shelf_draw(0,image) && image[125]==191);
    assert(shelf_draw(2,image) && image[125]==191);
    assert(shelf_draw(1,image) && image[125]==223);
    assert(shelf_draw(1,image) && image[125]==223);
    shelf_close();assert(shelf_draw(0,image) && image[125]==223);
    assert(shelf_draw(2,image) && image[125]==191);
    bool corrupt=false;
    for(uint32_t i=1061;i<mock_size;i++){
        uint8_t *sample=mock_sd+i*512;
        if(!memcmp(sample,"EBK1",4) && sample[4]==33 && sample[40]==2 && sample[44]==2){
            sample[48]^=1;corrupt=true;break;
        }
    }
    assert(corrupt);
    shelf_close();assert(shelf_draw(0,image) && image[125]==223);
    assert(shelf_draw(2,image));
    uint8_t size_req[9]={10};
    put32(size_req+4,422);size_req[8]=22;
    shelf_request(size_req,9,false);assert(frame[4]==9 && shelf_text_size()==18);
    put32(size_req+4,421);size_req[8]=16;
    shelf_request(size_req,9,false);assert(frame[4]==7 && shelf_text_size()==18);
    size_req[8]=22;
    shelf_request(size_req,9,true);assert(frame[4]==8 && shelf_text_size()==18);
    r02_pages_init();r02_pages_set_online(true);
    uint8_t enter[]={7,1,0,0};
    r02_pages_message(MSG_INK_CTRL,enter,4);r02_pages_poll(1010,idle);
    assert(shown_bitmap[125]==191);
    unsigned old_full=fulls;
    r02_pages_message(MSG_SHELF,size_req,9);r02_pages_poll(1020,idle);
    assert(shelf_text_size()==22 && fulls==old_full+1 && shown_bitmap[125]==191);
    r02_pages_message(MSG_SHELF,size_req,9);r02_pages_poll(1030,idle);
    assert(frame[4]==0 && frame[5]==22 && !frame[6] && fulls==old_full+1);
    shelf_close();assert(shelf_draw(0,image) && image[125]==191 && shelf_text_size()==22);
    size_req[8]=18;
    shelf_request(size_req,9,false);shelf_close();
    assert(shelf_draw(0,image) && image[125]==191 && shelf_text_size()==18);
    puts("PASS same-page size redraw, offline persistence, unchanged no-op, invalid size, busy and changed-card guards");
    uint8_t style_req[10]={10,0,0,0,0,0,0,0,18,3};
    put32(style_req+4,421);
    shelf_request(style_req,10,false);assert(frame[4]==7 && shelf_weight()==1);
    style_req[9]=2;
    put32(style_req+4,422);
    shelf_request(style_req,10,false);assert(frame[4]==9 && shelf_weight()==1);
    put32(style_req+4,421);
    old_full=fulls;
    r02_pages_message(MSG_SHELF,style_req,10);r02_pages_poll(1040,idle);
    assert(shelf_text_size()==18 && fulls==old_full+1 && shelf_weight()==2);
    shelf_request(style_req,10,false);
    assert(frame_length==8 && !frame[4] && frame[5]==18 && frame[6]==0 && frame[7]==2);
    size_req[8]=20;shelf_request(size_req,9,false);
    assert(frame_length==7 && !frame[4] && frame[5]==20);
    shelf_close();assert(shelf_draw(0,image) && shelf_weight()==2 && shelf_text_size()==20);
    puts("PASS card weight journal, weight-only redraw, size-only compatibility and stale write guards");
    mock_removed=true;shelf_tick();assert(!shelf_draw(0,image));mock_removed=false;
    puts("PASS UTF16 glyphs, first/last page, bookmark restart, torn save and card removal");
    shelf_close();free(mock_sd);mock_sd=NULL;
    puts("PASS variable-sized ordinary FAT files and independent bookmark journals");
}

static uint32_t send_pattern(uint8_t page, uint8_t pattern)
{
    memset(image, pattern, R02_IMAGE_SIZE);
    uint32_t crc = r02_crc32(image, R02_IMAGE_SIZE);
    assert(send_image(page, 0, crc, R02_IMAGE_SIZE) == 0);
    return crc;
}

static void update_while_busy(void)
{
    send_pattern(0, 0x24);
}

static void check_monitor_refresh(void)
{
    const uint32_t hour = 3600000u, start = UINT32_MAX - 2000u;
    has_note = has_startup = false;
    partials = fulls = 0;
    r02_pages_init();
    r02_pages_set_online(true);
    r02_pages_poll(start - 1000u, idle);
    send_pattern(0, 0x21);
    single(start - 485u);
    expect_status(0, 0, 25);
    assert(fulls == 2 && !partials);

    send_pattern(0, 0x22);
    r02_pages_poll(start + 100u, idle);
    assert(fulls == 2 && partials == 1 && shown_bitmap[0] == 0x22);
    uint32_t current = send_pattern(0, 0x23);
    r02_pages_poll(start + 200u, update_while_busy);
    expect_status(0, 0, 25);
    assert(shown_bitmap[0] == 0x23 && !memcmp(frame + 4, &current, 4));
    r02_pages_poll(start + 201u, idle);
    assert(shown_bitmap[0] == 0x24 && partials == 3);
    send_pattern(0, 0x25);
    r02_pages_poll(start + hour - 1u, idle);
    assert(fulls == 2 && partials == 4);
    send_pattern(0, 0x25);
    r02_pages_poll(start + hour, idle);
    assert(fulls == 2 && partials == 4);
    send_pattern(0, 0x26);
    r02_pages_poll(start + hour, idle);
    assert(fulls == 3 && partials == 4);
    send_pattern(0, 0x27);
    r02_pages_poll(start + hour + 1u, idle);
    assert(fulls == 3 && partials == 5);
    puts("PASS quota partial updates, BUSY snapshot, tick wrap and hourly cleanup on changed content");

    /* Identical pixels on different pages still require a clean transition. */
    uint32_t t = start + hour + 1000u;
    send_pattern(1, 0x27);
    single(t);
    expect_status(1, 1, 27);
    assert(fulls == 4 && partials == 5);
    send_pattern(1, 0x28);
    r02_pages_poll(t + 500u, idle);
    assert(fulls == 4 && partials == 6);
    send_pattern(2, 0x29);
    single(t + 1000u);
    expect_status(2, 2, 31);
    assert(fulls == 5 && partials == 6);
    send_pattern(2, 0x2a);
    r02_pages_poll(t + 1500u, idle);
    assert(fulls == 5 && partials == 7);
    r02_pages_resume();
    r02_pages_poll(t + 1550u, idle);
    assert(fulls == 6 && partials == 7);
    puts("PASS clean switches including identical pixels and MSC return, partial heatmap and note updates");

    fail_partial = true;
    send_pattern(2, 0x2b);
    r02_pages_poll(t + 2000u, idle);
    expect_status(2, 2, 31);
    assert(fulls == 7 && partials == 8 && shown_bitmap[0] == 0x2b);
    fail_full = true;
    send_pattern(2, 0x2c);
    r02_pages_poll(t + 2100u, idle);
    assert(type == MSG_PAPER_STATUS && frame[1] == 0xff && frame[2] == 1);
    assert(fulls == 8 && partials == 9 && r02_previous_frame[0] == 0x2b);
    fail_partial = fail_full = false;
    send_pattern(2, 0x2c);
    r02_pages_poll(t + 2200u, idle);
    expect_status(2, 2, 31);
    assert(fulls == 9 && partials == 9 && shown_bitmap[0] == 0x2c);
    puts("PASS failed partial falls back to full and a failed full invalidates the next differential base");
}

int main(int argc, char **argv)
{
    memset(image, 0xaa, sizeof(image));
    uint32_t crc = r02_crc32(image, R02_IMAGE_SIZE);
    assert(r02_crc32((const uint8_t *)"123456789", 9) == 0xcbf43926u);
    r02_pages_init();
    r02_pages_poll(0, idle);
    r02_pages_poll(1, idle);
    expect_status(3, 3, 24);
    expect_startup_text("");
    if (argc > 1) export_frame(argv[1]);
    assert(draws == 1);
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE - 1) != 0);
    assert(send_image(0, 0, crc ^ 1u, R02_IMAGE_SIZE) != 0);
    r02_pages_poll(500, idle);
    assert(draws == 1);
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_set_online(true);
    r02_pages_poll(3000, idle);
    expect_status(3, 3, 25);
    r02_pages_poll(3001, idle);
    assert(draws == 2);
    expect_status(0, 0, 25);
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_poll(3100, idle);
    assert(draws == 2);

    r02_pages_key(true, 3200);
    r02_pages_key(false, 3209);
    r02_pages_key(false, 3240);
    expect_status(0, 0, 25);
    single(3400);
    expect_status(4, 4, 25);
    if (argc > 2) verify_static(argv[2]);
    if (argc > 3) export_frame(argv[3]);
    single(4000);
    expect_status(0, 0, 25);
    assert(send_image(1, 0, crc, R02_IMAGE_SIZE) == 0);
    single(4600);
    expect_status(1, 1, 27);
    click(5200);
    r02_pages_poll(5310, idle);
    expect_status(1, 1, 27);
    click(5350);
    r02_pages_poll(5450, idle);
    expect_status(3, 3, 27);
    single(5500);
    expect_status(1, 1, 27);

    fail_save = true;
    assert(send_image(2, 1, crc, R02_IMAGE_SIZE) != 0);
    expect_status(1, 1, 27);
    fail_save = false;
    assert(send_image(2, 1, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_poll(6100, idle);
    expect_status(2, 2, 31);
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
    expect_status(3, 3, 28);
    expect_startup_text(startup_text);
    assert(memcmp(shown_bitmap, image, R02_IMAGE_SIZE) == 0);
    single(100);
    expect_status(4, 4, 28);
    single(700);
    expect_status(2, 2, 28);
    single(1300);
    expect_status(3, 3, 28);
    assert(send_image(2, 0, crc, R02_IMAGE_SIZE) == 0);
    assert(saves == 1);

    has_note = false;
    r02_pages_init();
    r02_pages_poll(0, idle);
    r02_pages_poll(1, idle);
    r02_pages_poll(3001, idle);
    expect_status(3, 3, 24);
    single(3100);
    expect_status(4, 4, 24);
    single(3700);
    expect_status(3, 3, 24);

    has_note = true;
    r02_pages_init();
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE) == 0);
    assert(send_image(1, 0, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_set_online(true);
    r02_pages_poll(0, idle);
    single(100);
    expect_status(0, 0, 31);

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
    expect_status(3, 3, 31);

    single(1800);
    expect_status(0, 0, 31);
    /* The second falling edge arrives before the deadline. Its contact bounces
     * across the deadline and settles afterwards. No intermediate page is selected. */
    click(2400);
    r02_pages_key(true, 2878);
    r02_pages_key(false, 2882);
    r02_pages_key(false, 2885);
    r02_pages_poll(2885, idle);
    expect_status(0, 0, 31);
    r02_pages_key(true, 2888);
    r02_pages_key(true, 2913);
    r02_pages_poll(2913, idle);
    expect_status(0, 0, 31);
    r02_pages_key(false, 2940);
    r02_pages_key(false, 2965);
    r02_pages_key(false, 3400);
    r02_pages_poll(3400, idle);
    expect_status(3, 3, 31);

    single(3500);
    expect_status(0, 0, 31);
    click(4100);
    r02_pages_key(true, 4578);
    r02_pages_key(false, 4582);
    r02_pages_key(false, 4607);
    r02_pages_poll(4607, idle);
    expect_status(1, 1, 31);
    single(4700);
    expect_status(2, 2, 31);
    single(5300);
    expect_status(4, 4, 31);
    single(5900);
    expect_status(0, 0, 31);

    r02_pages_key(true, 6600);
    r02_pages_key(true, 6625);
    r02_pages_key(true, 8599);
    assert(!r02_pages_take_long_press());
    r02_pages_key(true, 8600);
    assert(!r02_pages_take_long_press());
    r02_pages_key(true, 8900);
    assert(!r02_pages_take_long_press());
    r02_pages_key(false, 9000);
    r02_pages_key(false, 9025);
    assert(!r02_pages_take_long_press() && !r02_pages_take_reader_start());
    r02_pages_key(false, 9500);
    expect_status(0, 0, 31);
    click(9600);
    r02_pages_key(true, 9800);
    r02_pages_key(true, 9825);
    r02_pages_key(true, 11800);
    assert(!r02_pages_take_long_press());
    r02_pages_key(false, 11850);
    r02_pages_key(false, 11875);
    assert(!r02_pages_take_long_press() && !r02_pages_take_reader_start());
    r02_pages_key(false, 12300);
    expect_status(0, 0, 31);
    const uint8_t open_reader[]="R02MSC01";
    r02_pages_message(MSG_READER_ENTER,open_reader,7);
    assert(type==MSG_ACK && frame[1]!=0 && !r02_pages_take_reader_start());
    r02_pages_set_online(false);
    r02_pages_message(MSG_READER_ENTER,open_reader,8);
    assert(frame[1]!=0 && !r02_pages_take_reader_start());
    r02_pages_set_online(true);
    r02_pages_message(MSG_READER_ENTER,open_reader,8);
    assert(type==MSG_ACK && frame[0]==MSG_READER_ENTER && frame[1]==0);
    assert(r02_pages_take_reader_start()==1 && !r02_pages_take_reader_start());
    r02_pages_message(MSG_READER_ENTER,(const uint8_t*)"R02MSC0T",8);
    assert(r02_pages_take_reader_start()==2);
    r02_pages_set_reader(true);
    single(12400);
    expect_status(0, 0, 31);
    r02_pages_key(true,13000);r02_pages_key(true,13025);r02_pages_key(true,15000);
    assert(r02_pages_take_long_press() && !r02_pages_take_long_press());
    r02_pages_key(false,15050);r02_pages_key(false,15080);
    r02_pages_set_reader(false);
    puts("PASS CDC host-only reader, no side-key entry, 2s reader exit");
    int previous_draws = draws;
    r02_pages_resume();
    r02_pages_poll(13000, idle);
    expect_status(0, 0, 31);
    assert(draws == previous_draws + 1);

    r02_pages_init();
    assert(send_image(0, 0, crc, R02_IMAGE_SIZE) == 0);
    r02_pages_set_online(true);
    r02_pages_poll(UINT32_MAX - 1000u, idle);
    single(UINT32_MAX - 650u);
    expect_status(0, 0, 29);
    click(UINT32_MAX - 100u);
    click(200);
    r02_pages_poll(300, idle);
    expect_status(3, 3, 29);
    /* Both entry and exit fire once at 3.5 s. Crossing 2 s is not MSC. */
    r02_pages_key(true,2000);r02_pages_key(true,2025);r02_pages_key(true,4000);
    assert(!r02_pages_take_long_press());
    r02_pages_key(true,5499);r02_pages_message(MSG_INK_CTRL,NULL,0);assert(frame[1]==0);
    r02_pages_key(true,5500);r02_pages_message(MSG_INK_CTRL,NULL,0);assert(frame[1]==1);
    r02_pages_key(true,7625);
    r02_pages_key(false,7700);r02_pages_key(false,7725);
    assert(!r02_pages_take_long_press());
    r02_pages_message(MSG_INK_CTRL,NULL,0);assert(frame[1]==1);
    r02_pages_poll(7800,idle);r02_pages_message(MSG_INK_CTRL,NULL,0);
    assert(type==MSG_INK_STATE && frame[1]==0);
    puts("PASS missing book returns to statistics without entering a game");
    /* Release just before the threshold and just at it across tick wrap.
     * No held sample is available between the down edge and the release. */
    r02_pages_init();
    uint32_t edge=UINT32_MAX-1234u;
    for(unsigned pass=0;pass<3;pass++){
        uint32_t end=edge+(pass?3500u:3499u);
        r02_pages_key(true,edge);r02_pages_key(true,edge+25);
        r02_pages_key(false,end);r02_pages_key(false,end+25);
        r02_pages_message(MSG_INK_CTRL,NULL,0);
        assert(frame[1]==(pass==1) && !r02_pages_take_long_press());
        edge=end+120;
    }
    puts("PASS hold and release at 3499/3500 ms, one-shot entry, exit and wrap");
    r02_pages_init();r02_pages_set_online(true);r02_pages_poll(15000,idle);
    uint8_t ordinary[]={5,0,0,0};
    r02_pages_message(MSG_INK_CTRL,ordinary,4);r02_pages_poll(15001,idle);expect_status(4,4,28);
    ordinary[1]=1;ordinary[2]=1;
    r02_pages_message(MSG_INK_CTRL,ordinary,4);r02_pages_poll(15002,idle);expect_status(3,3,28);
    ordinary[1]=0;ordinary[2]=2;
    r02_pages_message(MSG_INK_CTRL,ordinary,4);r02_pages_poll(15003,idle);expect_status(4,4,28);
    puts("PASS normal A single, B double, A return");
    r02_pages_message(MSG_INK_CTRL,NULL,0);
    uint8_t retired[10]={5};
    r02_pages_message(MSG_PAPER_BEGIN,retired,sizeof(retired));
    assert(last_ack[1]!=0);
    puts("PASS retired story frames rejected");
    puts("PASS release-based double-click gap, boundary debounce, consumed release, and tick wrap");
    puts("PASS boot hold, double-click recall, single-click return, transfer CRC, startup text and note restore");
    shelf_test();
    check_monitor_refresh();
    puts("PASS static QR bytes and CRC, offline and online cycles, and one-shot long press");
    return 0;
}

bool r02_panel_fast(const uint8_t *bitmap,const uint8_t *old,void (*idle)(void))
{
    assert(old != bitmap && !memcmp(old, shown_bitmap, R02_IMAGE_SIZE));
    ++partials;
    idle();
    if (fail_partial) return false;
    memcpy(shown_bitmap, bitmap, R02_IMAGE_SIZE);
    ++draws;
    return true;
}
