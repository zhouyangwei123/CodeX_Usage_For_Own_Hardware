#include "led.h"
#include "paper.h"
#include "reader.h"
#include "usb_msc.h"
#include "sd_crc.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>

enum { BLOCKS = 32, CHUNK = 4096, TRANSFER = 19 * R02_SECTOR_SIZE, CAPACITY = 62304688 };
static uint8_t card[BLOCKS * R02_SECTOR_SIZE], data[TRANSFER], preview[R02_IMAGE_SIZE];
static uint8_t *out;
static const uint8_t *in;
static uint16_t out_size, in_size;
static uint32_t tick, tag;
static unsigned irq_lock, reads, writes, opens, syncs, draws, idle_calls, partials;
static bool inserted = true, powered, opening_fails, protect, in_halt, out_halt, reset_on_read;
static bool in_callback, in_refresh, cbw_during_refresh;
static r02_led_reader_mode led;
static unsigned overlapped_reads, overlapped_writes;
static bool short_read, early_out, short_write, reset_on_write;
static void host_out(const uint8_t *bytes, unsigned size);

static void put_le32(uint8_t *data, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) data[i] = value >> (8u * i);
}

static uint32_t le32(const uint8_t *p)
{
    return p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static uint32_t be32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3];
}

uint32_t r02_reader_now(void) { return tick; }
void r02_led_reader(r02_led_reader_mode state) { led = state; }
static void idle(void) { ++idle_calls; ++tick; }

uint32_t r02_msc_usb_lock(void)
{
    assert(irq_lock == 0);
    irq_lock = 1;
    return 0;
}

void r02_msc_usb_unlock(uint32_t saved)
{
    assert(irq_lock == 1 && saved == 0);
    irq_lock = 0;
}

bool r02_msc_usb_receive(uint8_t *data, uint16_t size)
{
    assert(irq_lock && !out && !out_halt && size <= CHUNK);
    out = data;
    out_size = size;
    return true;
}

bool r02_msc_usb_send(uint8_t *data, uint16_t size)
{
    assert(irq_lock && !in && !in_halt && size <= CHUNK);
    in = data;
    in_size = size;
    return true;
}

bool r02_msc_usb_pause_out(void)
{
    assert(irq_lock);
    out = NULL;
    return false;
}

void r02_msc_usb_stall(uint8_t endpoint)
{
    assert(irq_lock);
    if (endpoint == R02_MSC_IN) {
        in_halt = true;
        in = NULL;
    } else {
        assert(endpoint == R02_MSC_OUT);
        out_halt = true;
        out = NULL;
    }
}

static void reset(void)
{
    out = NULL;
    in = NULL;
    in_callback = true;
    r02_msc_reset();
    in_callback = false;
}

bool r02_sd_inserted(void) { return inserted; }

bool r02_sd_open(r02_sd_info *info, void (*idle_callback)(void))
{
    assert(!irq_lock && !in_callback && !in_refresh && !powered);
    ++opens;
    idle_callback();
    powered = inserted && !opening_fails;
    if (powered) *info = (r02_sd_info){CAPACITY, true, protect};
    return powered;
}

void r02_sd_off(void)
{
    assert(!irq_lock && !in_callback && !in_refresh);
    powered = false;
}

static bool transfer_ok(uint32_t lba, unsigned blocks)
{
    assert(!irq_lock && !in_callback && !in_refresh);
    assert(blocks > 0 && blocks <= 8 && lba + blocks <= BLOCKS);
    return powered && inserted;
}

unsigned r02_sd_read(uint32_t lba, unsigned blocks, uint8_t *out_data)
{
    if (!transfer_ok(lba, blocks)) return 0;
    ++reads;
    if (in) {
        assert(in != out_data);
        ++overlapped_reads;
        if (short_read) return blocks - 1;
    }
    if (reset_on_read) {
        reset_on_read = false;
        reset();
    }
    memcpy(out_data, card + lba * R02_SECTOR_SIZE, blocks * R02_SECTOR_SIZE);
    return blocks;
}

unsigned r02_sd_write(uint32_t lba, unsigned blocks, const uint8_t *in_data)
{
    if (!transfer_ok(lba, blocks)) return 0;
    ++writes;
    if (out) {
        assert(out != in_data);
        ++overlapped_writes;
        if (early_out) host_out(data + CHUNK, out_size);
        if (reset_on_write) reset();
        if (short_write) return 0;
    }
    memcpy(card + lba * R02_SECTOR_SIZE, in_data, blocks * R02_SECTOR_SIZE);
    return blocks;
}

bool r02_sd_sync(void)
{
    assert(!irq_lock && !in_callback && !in_refresh);
    ++syncs;
    return powered && inserted;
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

static void host_out(const uint8_t *bytes, unsigned size)
{
    assert(out && !out_halt && size <= out_size);
    memcpy(out, bytes, size);
    out = NULL;
    in_callback = true;
    r02_msc_out_done((uint16_t)size);
    in_callback = false;
}

static void cbw(const uint8_t *cdb, unsigned length, uint32_t count, bool data_in)
{
    uint8_t packet[31] = {0};
    put_le32(packet, 0x43425355u);
    put_le32(packet + 4, ++tag);
    put_le32(packet + 8, count);
    packet[12] = data_in ? 0x80 : 0;
    packet[14] = length;
    memcpy(packet + 15, cdb, length);
    host_out(packet, sizeof(packet));
}

bool r02_panel_refresh(const uint8_t *bitmap, void (*service)(void))
{
    assert(!irq_lock && !in_callback);
    assert(draws == 0 || !r02_msc_busy());
    in_refresh = true;
    ++draws;
    memcpy(preview, bitmap, sizeof(preview));
    if (cbw_during_refresh) {
        static const uint8_t read[] = {0x28, 0, 0, 0, 0, 0, 0, 0, 1, 0};
        cbw_during_refresh = false;
        cbw(read, sizeof(read), R02_SECTOR_SIZE, true);
    }
    unsigned read_calls = reads;
    service();
    service();
    assert(reads == read_calls);
    in_refresh = false;
    return true;
}

bool r02_panel_fast(const uint8_t *bitmap, const uint8_t *old, void (*service)(void))
{
    assert(old != bitmap && !memcmp(old, preview, sizeof(preview)));
    ++partials;
    return r02_panel_refresh(bitmap, service);
}

static void poll(void) { r02_reader_poll(false, idle); }

static void host_in(unsigned size)
{
    assert(in && !in_halt && in_size == size);
    in = NULL;
    in_callback = true;
    r02_msc_in_done();
    in_callback = false;
    poll();
}

static void clear(uint8_t endpoint)
{
    if (endpoint == R02_MSC_IN) in_halt = false;
    else out_halt = false;
    in_callback = true;
    r02_msc_clear_halt(endpoint);
    in_callback = false;
    poll();
}

static void status(uint8_t result, uint32_t residue)
{
    if (in_halt) clear(R02_MSC_IN);
    assert(in && in_size == 13 && le32(in) == 0x53425355u);
    assert(le32(in + 4) == tag && le32(in + 8) == residue && in[12] == result);
    host_in(13);
    poll();
}

static void nodata(const uint8_t *cdb, unsigned size, uint8_t result)
{
    cbw(cdb, size, 0, false);
    poll();
    status(result, 0);
}

static void sense(uint8_t key, uint8_t asc, uint8_t ascq)
{
    const uint8_t cdb[] = {3, 0, 0, 0, 18, 0};
    cbw(cdb, sizeof(cdb), 18, true);
    poll();
    assert(in && in_size == 18 && in[0] == 0x70);
    assert(in[2] == key && in[12] == asc && in[13] == ascq);
    host_in(18);
    status(0, 0);
}

static void set_inserted(bool next)
{
    inserted = next;
    poll();
    tick += 49;
    poll();
    ++tick;
    poll();
}

static void check_scsi_responses(void)
{
    const uint8_t inquiry[] = {0x12, 0, 0, 0, 36, 0};
    cbw(inquiry, sizeof(inquiry), 36, true);
    poll();
    assert(in && in[1] == 0x80 && !memcmp(in + 8, "CodeX   ", 8));
    host_in(36);
    status(0, 0);

    cbw(inquiry, sizeof(inquiry), 64, true);
    poll();
    host_in(36);
    assert(in_halt);
    status(0, 28);

    const uint8_t capacity[10] = {0x25};
    cbw(capacity, sizeof(capacity), 8, true);
    poll();
    assert(in && be32(in) == CAPACITY - 1 && be32(in + 4) == R02_SECTOR_SIZE);
    host_in(8);
    status(0, 0);

    const uint8_t format[] = {0x23, 0, 0, 0, 0, 0, 0, 0, 12, 0};
    cbw(format, sizeof(format), 12, true);
    poll();
    assert(in && in[3] == 8 && be32(in + 4) == CAPACITY && be32(in + 8) == 0x02000200);
    host_in(12);
    status(0, 0);

    const uint8_t mode6[] = {0x1a, 0, 0x3f, 0, 24, 0};
    cbw(mode6, sizeof(mode6), 24, true);
    poll();
    assert(in && in[0] == 23 && in[4] == 8 && in[6] == 0);
    host_in(24);
    status(0, 0);
    const uint8_t mode10[] = {0x5a, 0, 8, 0, 0, 0, 0, 0, 28, 0};
    cbw(mode10, sizeof(mode10), 28, true);
    poll();
    assert(in && in[1] == 26 && in[8] == 8 && in[10] == 0);
    host_in(28);
    status(0, 0);
}

static void check_io_and_refresh(void)
{
    const uint8_t write[] = {0x2a, 0, 0, 0, 0, 2, 0, 0, 19, 0};
    const uint8_t read[] = {0x28, 0, 0, 0, 0, 2, 0, 0, 19, 0};
    for (unsigned i = 0; i < sizeof(data); ++i) data[i] = (uint8_t)(i ^ (i >> 8));
    cbw(write, sizeof(write), sizeof(data), false);
    assert(writes == 0);
    poll();
    assert(led == R02_LED_READER_ACTIVE);
    for (unsigned off = 0; off < sizeof(data);) {
        unsigned size = sizeof(data) - off > CHUNK ? CHUNK : sizeof(data) - off;
        tick += 2700;
        poll();
        assert(draws == 1 && out_size == size);
        unsigned old_writes = writes;
        host_out(data + off, size);
        assert(writes == old_writes);
        poll();
        assert(writes == old_writes + 1);
        off += size;
    }
    status(0, 0);
    assert(writes == 3 && memcmp(card + 2 * R02_SECTOR_SIZE, data, sizeof(data)) == 0);

    cbw(read, sizeof(read), sizeof(data), true);
    assert(reads == 0);
    poll();
    for (unsigned off = 0; off < sizeof(data);) {
        unsigned size = sizeof(data) - off > CHUNK ? CHUNK : sizeof(data) - off;
        assert(in && in_size == size && memcmp(in, data + off, size) == 0);
        tick += 2700;
        poll();
        assert(draws == 1 && led == R02_LED_READER_ACTIVE);
        host_in(size);
        off += size;
    }
    status(0, 0);
    assert(reads == 3 && led == R02_LED_READER_IDLE);
    assert(overlapped_reads == 2 && overlapped_writes == 2);
    assert(r02_reader_get_status()->read_bytes == sizeof(data));
    assert(r02_reader_get_status()->written_bytes == sizeof(data));

    tick += 1999;
    poll();
    assert(draws == 1);
    ++tick;
    cbw_during_refresh = true;
    poll();
    assert(draws == 2 && partials == 1 && !in && reads == 3);
    poll();
    assert(reads == 4 && in && in_size == R02_SECTOR_SIZE);
    host_in(R02_SECTOR_SIZE);
    status(0, 0);
    tick += 1999;
    poll();
    assert(draws == 2);
    tick += 3001;
    poll();
    assert(draws == 3 && partials == 2);
    tick += 6000;
    poll();
    assert(draws == 3);

    const uint8_t verify[] = {0x2f, 0, 0, 0, 0, 2, 0, 0, 19, 0};
    cbw(verify, sizeof(verify), 0, false);
    for (unsigned i = 0; i < 3; ++i) poll();
    status(0, 0);
    const uint8_t compare[] = {0x2f, 2, 0, 0, 0, 2, 0, 0, 1, 0};
    cbw(compare, sizeof(compare), R02_SECTOR_SIZE, false);
    poll();
    host_out(data, R02_SECTOR_SIZE);
    poll();
    status(0, 0);
    data[0] ^= 1;
    cbw(compare, sizeof(compare), R02_SECTOR_SIZE, false);
    poll();
    host_out(data, R02_SECTOR_SIZE);
    poll();
    assert(!out_halt);
    status(1, R02_SECTOR_SIZE);
    sense(0x0e, 0x1d, 0);

    const uint8_t sync[10] = {0x35};
    nodata(sync, sizeof(sync), 0);
    assert(syncs == 1);
}

static void check_crc(void)
{
    assert(r02_sd_crc16((const uint8_t *)"123456789", 9) == 0x31c3);
    uint16_t reference = 0;
    uint32_t seed = 613;
    for (unsigned i = 0; i < R02_SECTOR_SIZE; ++i) {
        seed = seed * 1664525u + 1013904223u;
        data[i] = (uint8_t)(seed >> 24);
        reference ^= (uint16_t)data[i] << 8;
        for (unsigned bit = 0; bit < 8; ++bit)
            reference = (uint16_t)((reference << 1) ^ ((reference & 0x8000u) ? 0x1021u : 0));
        assert(r02_sd_crc16(data, i + 1) == reference);
    }
}

static void check_pipeline(void)
{
    const uint8_t read[] = {0x28, 0, 0, 0, 0, 0, 0, 0, 9, 0};
    const uint8_t write[] = {0x2a, 0, 0, 0, 0, 0, 0, 0, 9, 0};
    const uint8_t load[] = {0x1b, 0, 0, 0, 3, 0};
    const unsigned bytes = CHUNK + R02_SECTOR_SIZE;

    /* The short tail can arrive before the preceding write completes. */
    early_out = true;
    cbw(write, sizeof(write), bytes, false);
    poll();
    host_out(data, CHUNK);
    poll();
    assert(!in && !out && r02_msc_busy());
    poll();
    status(0, 0);
    assert(!memcmp(card, data, bytes));

    /* An error discards the queued OUT without reporting its bytes as written. */
    short_write = true;
    unsigned before = writes;
    cbw(write, sizeof(write), bytes, false);
    poll();
    host_out(data, CHUNK);
    poll();
    assert(out_halt && !out);
    status(1, bytes);
    clear(R02_MSC_OUT);
    sense(3, 0x0c, 2);
    assert(writes == before + 1);
    short_write = early_out = false;
    nodata(load, sizeof(load), 0);

    /* Do not stall the good data that is still being sent. */
    cbw(read, sizeof(read), bytes, true);
    poll();
    short_read = true;
    poll();
    poll();
    assert(in && in_size == CHUNK && !in_halt && !memcmp(in, data, CHUNK));
    host_in(CHUNK);
    assert(in_halt);
    status(1, R02_SECTOR_SIZE);
    sense(3, 0x11, 0);
    short_read = false;
    nodata(load, sizeof(load), 0);

    cbw(read, sizeof(read), bytes, true);
    poll();
    reset_on_read = true;
    poll();
    assert(!in && !out && !reset_on_read);
    clear(R02_MSC_IN);
    clear(R02_MSC_OUT);
    cbw(write, sizeof(write), bytes, false);
    poll();
    reset_on_write = true;
    host_out(data, CHUNK);
    poll();
    reset_on_write = false;
    assert(!in && !out);
    clear(R02_MSC_OUT);
    clear(R02_MSC_IN);

    /* Even if IN completes before a prefetch poll, serve the tail once. */
    cbw(read, sizeof(read), bytes, true);
    poll();
    host_in(CHUNK);
    assert(in && !memcmp(in, data + CHUNK, R02_SECTOR_SIZE));
    host_in(R02_SECTOR_SIZE);
    status(0, 0);
}

static void check_media_and_reset(void)
{
    const uint8_t tur[6] = {0};
    const uint8_t prevent[] = {0x1e, 0, 0, 0, 1, 0};
    const uint8_t allow[] = {0x1e, 0, 0, 0, 0, 0};
    const uint8_t eject[] = {0x1b, 0, 0, 0, 2, 0};
    const uint8_t load[] = {0x1b, 0, 0, 0, 3, 0};
    const uint8_t read[] = {0x28, 0, 0, 0, 0, 0, 0, 0, 1, 0};
    nodata(tur, sizeof(tur), 0);
    inserted = false;
    poll();
    tick += 49;
    poll();
    assert(r02_reader_get_status()->state == R02_READER_READY && powered);
    ++tick;
    poll();
    assert(r02_reader_get_status()->state == R02_READER_NO_CARD && !powered);
    assert(led == R02_LED_READER_WARNING);
    nodata(tur, sizeof(tur), 1);
    sense(6, 0x28, 0);
    nodata(tur, sizeof(tur), 1);
    sense(2, 0x3a, 0);

    set_inserted(true);
    nodata(tur, sizeof(tur), 1);
    sense(6, 0x28, 0);
    nodata(tur, sizeof(tur), 0);
    nodata(prevent, sizeof(prevent), 0);
    nodata(eject, sizeof(eject), 1);
    sense(5, 0x53, 2);
    assert(powered);
    nodata(allow, sizeof(allow), 0);
    nodata(eject, sizeof(eject), 0);
    assert(!powered && r02_reader_get_status()->state == R02_READER_EJECTED);
    nodata(tur, sizeof(tur), 1);
    sense(2, 0x3a, 0);
    nodata(load, sizeof(load), 0);
    assert(powered);

    cbw(read, sizeof(read), 64, true);
    poll();
    assert(in_halt);
    status(2, 64);
    assert(in_halt && out_halt && !out);
    clear(R02_MSC_OUT);
    assert(out_halt && !out);
    reset();
    clear(R02_MSC_IN);
    assert(!out);
    clear(R02_MSC_OUT);
    assert(out);
    uint8_t bad[31] = {0};
    host_out(bad, sizeof(bad));
    poll();
    assert(in_halt && out_halt && !in);
    reset();
    clear(R02_MSC_IN);
    clear(R02_MSC_OUT);
    nodata(tur, sizeof(tur), 0);

    reset_on_read = true;
    cbw(read, sizeof(read), R02_SECTOR_SIZE, true);
    poll();
    assert(!in && !out);
    clear(R02_MSC_IN);
    assert(!out);
    clear(R02_MSC_OUT);
    nodata(tur, sizeof(tur), 0);

    protect = true;
    set_inserted(false);
    set_inserted(true);
    nodata(tur, sizeof(tur), 1);
    sense(6, 0x28, 0);
    const uint8_t write[] = {0x2a, 0, 0, 0, 0, 0, 0, 0, 1, 0};
    cbw(write, sizeof(write), R02_SECTOR_SIZE, false);
    poll();
    assert(out_halt);
    status(1, R02_SECTOR_SIZE);
    clear(R02_MSC_OUT);
    sense(7, 0x27, 0);

    cbw(read, sizeof(read), R02_SECTOR_SIZE, true);
    poll();
    r02_msc_request_stop();
    assert(!r02_msc_can_stop());
    host_in(R02_SECTOR_SIZE);
    status(0, 0);
    assert(r02_msc_can_stop() && !out);
}

int main(int argc, char **argv)
{
    r02_reader_enter(idle);
    assert(opens == 1 && draws == 1 && powered && !out && idle_calls >= 50);
    assert(r02_reader_get_status()->state == R02_READER_READY);
    r02_msc_configured(true);
    poll();
    check_scsi_responses();
    check_io_and_refresh();
    if (argc > 1) {
        FILE *file = fopen(argv[1], "wb");
        assert(file && fwrite(preview, 1, sizeof(preview), file) == sizeof(preview));
        assert(fclose(file) == 0);
    }
    check_crc();
    check_pipeline();
    check_media_and_reset();
    r02_msc_configured(false);
    r02_reader_leave();
    assert(!powered && led == R02_LED_READER_OFF);
    opening_fails = true;
    r02_reader_enter(idle);
    assert(!powered && r02_reader_get_status()->state == R02_READER_ERROR);
    assert(led == R02_LED_READER_WARNING);
    r02_msc_configured(true);
    poll();
    assert(out);
    r02_msc_request_stop();
    assert(r02_msc_can_stop() && !out);
    r02_msc_configured(false);
    r02_reader_leave();
    opening_fails=false;inserted=true;
    int before=(int)opens;
    r02_reader_probe(true);
    r02_reader_enter(idle);
    poll();
    assert(!powered && (int)opens==before && r02_reader_get_status()->state==R02_READER_NO_CARD);
    r02_reader_leave();
    puts("PASS host probe isolates media even with a card physically present");
    puts("PASS BOT/SCSI responses, residues and reset recovery, including reset during card I/O");
    puts("PASS multi-chunk READ/WRITE, VERIFY, write protection, hot-plug sense, and safe eject");
    puts("PASS reader refresh is gated by active I/O, 2 s quiet, 5 s spacing, and frame CRC");
    return 0;
}
