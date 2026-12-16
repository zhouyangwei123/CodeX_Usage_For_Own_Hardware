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
static void shelf_test(void)
{
    mock_size=131072;
    mock_sd=calloc(mock_size,512);assert(mock_sd);
    uint8_t *dir=mock_sd+128*512,*file=mock_sd+136*512;
    put16(mock_sd+11,512);mock_sd[13]=8;put16(mock_sd+14,32);mock_sd[16]=1;
    put32(mock_sd+36,96);put32(mock_sd+44,2);
    memcpy(dir,"R02INK  BIN",11);put32(dir+28,65536*512);put16(dir+26,3);
    for(unsigned k=3;k<8195;k++)put32(mock_sd+32*512+4*k,k+1);
    put32(mock_sd+32*512+4*8194,0xfffffff);
    memcpy(file,"R02INK13",8);put32(file+8,421);
    uint8_t pack[6*4096]={0},msg[128]={1};
    for(int i=0;i<4;i++){
        unsigned index=1+i*10;
        put32(pack+i*8+4,index);
        uint8_t *p=pack+index*512;p[0]=83+i;
        put32(p+5000,r02_crc32(p,5000));
    }
    put16(pack+16,3);put16(pack+18,65535);put16(pack+24,2);put16(pack+26,65535);
    put32(msg+4,0x334b4e49);put32(msg+44,6);put32(msg+48,4);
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
            if(o==4096){msg[0]=0;shelf_request(msg,4,false);assert(frame[4]==6);}
        }
        msg[0]=3;shelf_request(msg,4,false);assert(!frame[4]);
        msg[0]=0;shelf_request(msg,4,false);assert(frame[4]==0 && frame[10]==33+s);
    }
    puts("PASS card double-title upload, unpublished partial package and readback");
    assert(shelf_draw(0,image) && image[0]==83);
    assert(shelf_draw(1,image) && shelf_draw(2,image) && image[0]==85);
    assert(shelf_draw(1,image) && image[0]==86);
    shelf_close();
    assert(shelf_draw(0,image) && shelf_draw(2,image) && image[0]==85);
    assert(shelf_draw(2,image) && image[0]==83);
    assert(shelf_draw(1,image) && shelf_draw(2,image) && image[0]==86);
    assert(shelf_draw(1,image) && image[0]==85);
    file[(1+8190+1)*512+48]^=1;
    shelf_close();assert(shelf_draw(0,image) && shelf_draw(1,image) && shelf_draw(2,image) && image[0]==86);
    assert(shelf_draw(2,image) && shelf_draw(1,image) && shelf_post());
    mock_removed=true;shelf_tick();assert(!shelf_draw(0,image));mock_removed=false;
    puts("PASS offline A/B, power cycle, independent progress, torn save, eject fallback");
    /* Place the directory entry in a later root cluster and split the
       story across a cluster boundary in the middle of a 5,000 byte frame. */
    memcpy(mock_sd+(128+8198*8)*512,dir,32);memset(dir,0xe5,8*512);
    put32(mock_sd+32*512+4*2,8200);
    memcpy(mock_sd+(128+8199*8)*512,file+8*512,8*512);
    put32(mock_sd+32*512+4*3,8201);put32(mock_sd+32*512+4*8201,5);
    assert(shelf_draw(0,image) && image[0]==83);
    shelf_close();
    puts("PASS chained root directory and fragmented library file");
    mock_sd[32*512+4*6]=32;
    msg[0]=0;shelf_request(msg,4,false);assert(frame[4]==4);
    memset(mock_sd,0,128*512);memset(dir,0,512);
    memcpy(mock_sd+3,"EXFAT   ",8);mock_sd[108]=9;mock_sd[109]=3;
    put32(mock_sd+80,32);put32(mock_sd+88,128);put32(mock_sd+96,2);
    dir[0]=0x85;dir[32]=0xc0;dir[33]=3;dir[35]=10;
    put32(dir+40,65536*512);put32(dir+52,3);put32(dir+56,65536*512);
    dir[64]=0xc1;for(unsigned j=0;j<10;j++)dir[66+j*2]="R02INK.BIN"[j];
    assert(shelf_draw(0,image) && image[0]==83);
    shelf_close();free(mock_sd);mock_sd=NULL;
    puts("PASS rejects invalid FAT chain and locates contiguous exFAT");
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
    /* >5s chooses the game once; crossing 2s must not request a USB reset. */
    r02_pages_key(true,2000);r02_pages_key(true,2025);r02_pages_key(true,4000);
    assert(!r02_pages_take_long_press());
    r02_pages_key(true,6999);r02_pages_message(MSG_INK_CTRL,NULL,0);assert(frame[1]==0);
    r02_pages_key(true,7000);r02_pages_key(true,7625);
    r02_pages_key(false,7700);r02_pages_key(false,7725);
    assert(!r02_pages_take_long_press());
    r02_pages_poll(7800,idle);r02_pages_message(MSG_INK_CTRL,NULL,0);
    assert(type==MSG_INK_STATE && frame[1]==1 && frame[3]==0);
    int held_draws=draws;
    uint8_t cmd[]={1,0,frame[7],frame[8]};
    r02_pages_message(MSG_INK_CTRL,cmd,4);r02_pages_poll(8000,idle);
    r02_pages_message(MSG_INK_CTRL,cmd,4); /* delayed duplicate */
    assert(frame[3]==2 && draws==held_draws+1);
    click(8200);r02_pages_poll(8400,idle);assert(kept.room==3);
    r02_pages_key(true,8500);r02_pages_key(true,8530);
    r02_pages_key(false,9100);r02_pages_key(false,9130);
    r02_pages_poll(9200,idle);
    assert(kept.room==6 && kept.cards==2);
    uint8_t pet[]={2,4,0,0};
    r02_pages_message(MSG_INK_CTRL,pet,4);r02_pages_poll(9300,idle);
    assert(kept.item==4);
    held_draws=draws;
    assert(send_image(2,1,crc,R02_IMAGE_SIZE)==0);
    r02_pages_poll(9450,idle);assert(draws==held_draws);
    expect_status(3,3,29);
    r02_pages_key(true,9500);r02_pages_key(true,9530);
    r02_pages_key(false,14501);r02_pages_key(false,14531);
    r02_pages_poll(14600,idle);assert(!r02_pages_take_long_press());
    assert(draws==held_draws+1);
    expect_status(3,3,29);
    r02_pages_init();r02_pages_message(MSG_INK_CTRL,NULL,0);
    assert(frame[3]==6 && frame[5]==4 && frame[1]==0);
    r02_pages_set_online(true);
    uint8_t remote[]={4,1,frame[7],frame[8]};
    r02_pages_message(MSG_INK_CTRL,remote,4);
    r02_pages_poll(14700,idle);
    assert(type==MSG_INK_STATE && frame[1] && frame[3]==6);
    r02_pages_set_reader(true);r02_pages_set_reader(false);r02_pages_resume();
    r02_pages_poll(14800,idle);assert(type==MSG_INK_STATE && frame[1] && frame[3]==6);
    puts("PASS game is restored after host-triggered MSC");
    r02_pages_init();r02_pages_set_online(true);r02_pages_poll(15000,idle);
    uint8_t ordinary[]={5,0,0,0};
    r02_pages_message(MSG_INK_CTRL,ordinary,4);r02_pages_poll(15001,idle);expect_status(4,4,28);
    ordinary[1]=1;ordinary[2]=1;
    r02_pages_message(MSG_INK_CTRL,ordinary,4);r02_pages_poll(15002,idle);expect_status(3,3,28);
    ordinary[1]=0;ordinary[2]=2;
    r02_pages_message(MSG_INK_CTRL,ordinary,4);r02_pages_poll(15003,idle);expect_status(4,4,28);
    puts("PASS normal A single, B double, A return");
    r02_pages_message(MSG_INK_CTRL,NULL,0);
    assert(!send_image(5,0,crc,R02_IMAGE_SIZE)); r02_pages_poll(15004,idle);
    assert(frame_length==15 && frame[10] && !frame[12] && !memcmp(image,shown_bitmap,5000));
    click(15005);assert(frame[11]==1);click(15200);assert(frame[11]==1);
    for(unsigned i=1;i<=8;i++){
        image[3]^=1u;assert(!send_image(5,0,r02_crc32(image,5000),5000));
        r02_pages_poll(15700+i,idle);
        assert(!frame[11] && frame[12]==i%8);
    }
    r02_pages_poll(37000,idle);expect_status(4,4,28);
    puts("PASS host story RAM, action latch, differential cycle and heartbeat exit");
    puts("PASS 5s mode, 600ms choice, remote revision, feed, restore and background transfer");
    puts("PASS release-based double-click gap, boundary debounce, consumed release, and tick wrap");
    puts("PASS boot hold, double-click recall, single-click return, transfer CRC, startup text and note restore");
    shelf_test();
    puts("PASS static QR bytes and CRC, offline and online cycles, and one-shot long press");
    return 0;
}

bool r02_panel_fast(const uint8_t *bitmap,const uint8_t *old,void (*idle)(void))
{ (void)old; return r02_panel_refresh(bitmap,idle); }
