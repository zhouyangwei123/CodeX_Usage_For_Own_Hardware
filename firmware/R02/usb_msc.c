#include "usb_msc.h"
#include "reader.h"
#include <stddef.h>
#include <string.h>

enum {
    CBW_SIZE = 31, CSW_SIZE = 13, CHUNK_BLOCKS = 8, EXIT_TIMEOUT_MS = 2000,
    PASSED = 0, FAILED = 1, PHASE_ERROR = 2,
    IN_CLEARED = 1, OUT_CLEARED = 2, BOTH_CLEARED = 3
};
enum phase { OFF, ARM, CBW, MEDIA, DATA_IN, DATA_OUT, CLEAR_IN, CSW, RECOVERY };
enum operation { NONE, READ, WRITE, VERIFY, COMPARE, SYNC, START, EJECT, PREVENT };
enum direction { NO_DATA, TO_HOST, FROM_HOST };

typedef struct { uint8_t key, asc, ascq; } sense_data;
static sense_data sense;

static volatile struct {
    uint32_t generation;
    uint16_t received;
    uint8_t cleared;
    bool configured, reset, out_done, in_done;
} events;

static struct {
    enum phase phase;
    enum operation work;
    enum direction host;
    uint32_t generation, tag, residue, out_remaining, lba, last_progress;
    uint16_t blocks, size;
    uint8_t result, recovery_cleared, prefetched_blocks;
    bool second, prefetched;
    bool held, reset_required, out_halted, stop_requested, cbw_pending;
} bot;

/* The USB IRQ and the SPI DMA must never own the same payload. CBWs,
 * small responses and VERIFY always start with the primary buffer. */
static uint8_t buffer[CHUNK_BLOCKS * R02_SECTOR_SIZE];
static uint8_t alternate[sizeof(buffer)];
static uint8_t *chunk(bool second) { return second ? alternate : buffer; }

static uint8_t verify_sector[R02_SECTOR_SIZE];
static uint8_t csw[CSW_SIZE + 1]; /* The PMA driver reads 16-bit words. */

static uint16_t be16(const uint8_t *p) { return (uint16_t)((p[0] << 8) | p[1]); }

static uint32_t be32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3];
}

static uint32_t le32(const uint8_t *p)
{
    return p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static void put_be32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) p[i] = (uint8_t)(value >> (24u - 8u * i));
}

static void put_le32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) p[i] = (uint8_t)(value >> (8u * i));
}

static unsigned smaller(unsigned a, unsigned b) { return a < b ? a : b; }

static void event_restart(bool configured, bool reset)
{
    events.configured = configured;
    events.reset = reset;
    events.in_done = events.out_done = false;
    events.cleared = 0;
    ++events.generation;
}

void r02_msc_configured(bool configured) { event_restart(configured, false); }
void r02_msc_reset(void) { event_restart(true, true); }
void r02_msc_clear_halt(uint8_t ep) { events.cleared |= ep == R02_MSC_IN ? IN_CLEARED : OUT_CLEARED; }
void r02_msc_out_done(uint16_t count) { events.received = count; events.out_done = true; }
void r02_msc_in_done(void) { events.in_done = true; }

void r02_msc_begin(void)
{
    event_restart(false, false);
    memset(&bot, 0, sizeof(bot));
    sense = (sense_data){0};
}

static void progress(void) { bot.last_progress = r02_reader_now(); }

static bool busy(void)
{
    if (bot.phase == CBW) return events.out_done || bot.cbw_pending;
    return bot.phase != OFF && bot.phase != ARM && bot.phase != RECOVERY;
}

bool r02_msc_busy(void)
{
    uint32_t saved = r02_msc_usb_lock();
    bool active = busy();
    r02_msc_usb_unlock(saved);
    return active;
}

bool r02_msc_hold_if_idle(void)
{
    uint32_t saved = r02_msc_usb_lock();
    bool idle = !busy();
    if (idle) bot.held = true;
    r02_msc_usb_unlock(saved);
    return idle;
}

void r02_msc_release(void) { bot.held = false; }
void r02_msc_request_stop(void)
{
    uint32_t saved = r02_msc_usb_lock();
    bot.stop_requested = true;
    progress();
    if (bot.phase == CBW && bot.generation == events.generation && !events.out_done) {
        /* NAK a new CBW while preserving one already accepted by the peripheral. */
        bot.cbw_pending = r02_msc_usb_pause_out();
        if (!bot.cbw_pending) bot.phase = ARM;
    }
    r02_msc_usb_unlock(saved);
}

bool r02_msc_can_stop(void)
{
    return !r02_msc_busy() || r02_reader_now() - bot.last_progress >= EXIT_TIMEOUT_MS;
}

static void recovery(void)
{
    r02_msc_usb_stall(R02_MSC_IN);
    r02_msc_usb_stall(R02_MSC_OUT);
    bot.phase = RECOVERY;
    bot.reset_required = true;
}

static void send_status(void)
{
    put_le32(csw, 0x53425355u);
    put_le32(csw + 4, bot.tag);
    put_le32(csw + 8, bot.residue);
    csw[12] = bot.result;
    bot.phase = CSW;
    if (!r02_msc_usb_send(csw, CSW_SIZE)) recovery();
}

static void complete(uint8_t result)
{
    bot.result = result;
    if (bot.residue && bot.host == TO_HOST) {
        r02_msc_usb_stall(R02_MSC_IN);
        bot.phase = CLEAR_IN;
    } else {
        if (bot.out_remaining) {
            r02_msc_usb_stall(R02_MSC_OUT);
            bot.out_halted = true;
        }
        send_status();
    }
}

static void fail(uint8_t key, uint8_t asc, uint8_t ascq)
{
    sense = (sense_data){key, asc, ascq};
    complete(FAILED);
}

static bool data_phase(enum direction device, uint32_t count)
{
    if (!count) device = NO_DATA;
    if (device != NO_DATA && (bot.host != device || bot.residue < count)) {
        complete(PHASE_ERROR);
        return false;
    }
    return true;
}

static void send_data(uint16_t size)
{
    bot.size = size;
    bot.phase = DATA_IN;
    if (!r02_msc_usb_send(chunk(bot.second), size)) recovery();
}

static void response(const uint8_t *data, unsigned size)
{
    if (!data_phase(TO_HOST, size)) return;
    if (!size) {
        complete(PASSED);
        return;
    }
    memcpy(buffer, data, size);
    send_data((uint16_t)size);
}

static sense_data media_sense(void)
{
    switch (r02_reader_get_status()->state) {
        case R02_READER_READY: return (sense_data){0};
        case R02_READER_ERROR: return (sense_data){2, 0x30, 0};
        default: return (sense_data){2, 0x3a, 0};
    }
}

static bool media_ready(void)
{
    sense_data current = media_sense();
    if (current.key) fail(current.key, current.asc, current.ascq);
    return current.key == 0;
}

static void inquiry(const uint8_t *cdb)
{
    static const uint8_t standard[36] = {
        0, 0x80, 0x04, 0x02, 31, 0, 0, 0,
        'C','o','d','e','X',' ',' ',' ',
        'T','F',' ','C','a','r','d',' ','R','e','a','d','e','r',' ',' ',
        '0','.','9',' '
    };
    static const uint8_t pages[] = {0, 0, 0, 1, 0};
    unsigned allocation = be16(cdb + 3);
    if (cdb[1] == 0 && cdb[2] == 0) response(standard, smaller(sizeof(standard), allocation));
    else if (cdb[1] == 1 && cdb[2] == 0) response(pages, smaller(sizeof(pages), allocation));
    else fail(5, 0x24, 0);
}

static void request_sense(const uint8_t *cdb)
{
    if (cdb[1] != 0) {
        fail(5, 0x24, 0);
        return;
    }
    if (!sense.key && r02_reader_take_attention()) sense = (sense_data){6, 0x28, 0};
    uint8_t data[18] = {0x70, 0, sense.key, 0, 0, 0, 0, 10, 0, 0, 0, 0, sense.asc, sense.ascq};
    sense = (sense_data){0};
    response(data, smaller(sizeof(data), cdb[4]));
}

static void capacity(const uint8_t *cdb)
{
    const r02_sd_info *card = &r02_reader_get_status()->card;
    uint8_t data[32] = {0};
    unsigned size;
    if (cdb[0] == 0x25) {
        size = 8;
        put_be32(data, (uint32_t)(card->sectors - 1u));
        put_be32(data + 4, R02_SECTOR_SIZE);
    } else if (cdb[0] == 0x23) {
        size = smaller(12, be16(cdb + 7));
        data[3] = 8;
        put_be32(data + 4, card->sectors > UINT32_MAX ? UINT32_MAX : (uint32_t)card->sectors);
        put_be32(data + 8, 0x02000000u | R02_SECTOR_SIZE);
    } else {
        size = smaller(sizeof(data), be32(cdb + 10));
        put_be32(data, (uint32_t)((card->sectors - 1u) >> 32));
        put_be32(data + 4, (uint32_t)(card->sectors - 1u));
        put_be32(data + 8, R02_SECTOR_SIZE);
    }
    response(data, size);
}

static void mode_sense(const uint8_t *cdb, bool wide)
{
    unsigned page = cdb[2] & 0x3fu;
    unsigned control = cdb[2] >> 6;
    if ((page != 0 && page != 8 && page != 0x3f) || cdb[3] != 0 || control == 3) {
        fail(5, 0x24, 0);
        return;
    }
    uint8_t data[28] = {0};
    unsigned header = wide ? 8 : 4;
    unsigned size = header;
    if (page != 0) {
        data[header] = 8; /* Caching page. WCE=0: writes complete on the card before CSW. */
        data[header + 1] = 18;
        size += 20;
    }
    uint8_t protect = r02_reader_get_status()->card.write_protected ? 0x80 : 0;
    data[wide ? 1 : 0] = size - (wide ? 2 : 1);
    data[wide ? 3 : 2] = protect;
    response(data, smaller(size, wide ? be16(cdb + 7) : cdb[4]));
}

static unsigned chunk_blocks(void) { return smaller(bot.blocks, CHUNK_BLOCKS); }

static void receive_chunk(unsigned remaining)
{
    bot.size = (uint16_t)(smaller(remaining, CHUNK_BLOCKS) * R02_SECTOR_SIZE);
    bot.phase = DATA_OUT;
    if (!r02_msc_usb_receive(chunk(bot.second), bot.size)) recovery();
}

static void blocks_command(const uint8_t *cdb, enum operation work)
{
    bot.lba = be32(cdb + 2);
    bot.blocks = be16(cdb + 7);
    if ((uint64_t)bot.lba + bot.blocks > r02_reader_get_status()->card.sectors && bot.blocks) {
        fail(5, 0x21, 0);
        return;
    }
    if (work == WRITE && r02_reader_get_status()->card.write_protected) {
        fail(7, 0x27, 0);
        return;
    }
    enum direction dir = work == READ ? TO_HOST : work == VERIFY ? NO_DATA : FROM_HOST;
    if (!data_phase(dir, dir == NO_DATA ? 0 : (uint32_t)bot.blocks * R02_SECTOR_SIZE)) return;
    if (!bot.blocks) {
        complete(PASSED);
        return;
    }
    bot.work = work;
    r02_reader_activity();
    if (dir == FROM_HOST) receive_chunk(bot.blocks);
    else bot.phase = MEDIA;
}

static void control(enum operation work)
{
    if (bot.host == NO_DATA) {
        bot.work = work;
        bot.phase = MEDIA;
    } else {
        /* A no-data command with an unexpected data phase must still terminate that phase. */
        fail(5, 0x24, 0);
    }
}

static void scsi(const uint8_t *cdb, unsigned length)
{
    unsigned required = cdb[0] < 0x20 ? 6 : cdb[0] == 0x9e ? 16 : 10;
    if (length < required) {
        fail(5, 0x24, 0);
        return;
    }
    if (cdb[0] == 0x12) return inquiry(cdb);
    if (cdb[0] == 0x03) return request_sense(cdb);
    if (r02_reader_take_attention()) {
        fail(6, 0x28, 0);
        return;
    }
    switch (cdb[0]) {
        case 0x00: /* TEST UNIT READY */
            if (media_ready()) complete(PASSED);
            break;
        case 0x1a: case 0x5a: /* MODE SENSE */
            mode_sense(cdb, cdb[0] == 0x5a);
            break;
        case 0x1b: /* START STOP UNIT */
            if ((cdb[4] & 0xfcu) != 0) fail(5, 0x24, 0);
            else if ((cdb[4] & 3u) == 2 && r02_reader_prevented()) fail(5, 0x53, 2);
            else if ((cdb[4] & 3u) == 2) control(EJECT);
            else if (cdb[4] & 1u) control(START);
            else if (r02_reader_get_status()->state == R02_READER_READY) control(SYNC);
            else complete(PASSED);
            break;
        case 0x1e: /* PREVENT ALLOW MEDIUM REMOVAL */
            if (cdb[4] > 1) fail(5, 0x24, 0);
            else {
                bot.blocks = cdb[4];
                control(PREVENT);
            }
            break;
        case 0x25: case 0x23: case 0x9e: /* Capacity / service action READ CAPACITY(16) */
            if ((cdb[0] == 0x9e && cdb[1] != 0x10) ||
                (cdb[0] == 0x25 && (cdb[8] != 0 || be32(cdb + 2) != 0)))
                fail(5, 0x24, 0);
            else if (media_ready()) capacity(cdb);
            break;
        case 0x28: case 0x2a: /* READ / WRITE */
            if (cdb[1] & 0xe1u) fail(5, 0x24, 0);
            else if (media_ready()) blocks_command(cdb, cdb[0] == 0x28 ? READ : WRITE);
            break;
        case 0x2f: /* VERIFY */
            if (cdb[1] & 0xe5u) fail(5, 0x24, 0);
            else if (media_ready()) blocks_command(cdb, cdb[1] & 2u ? COMPARE : VERIFY);
            break;
        case 0x35: /* SYNCHRONIZE CACHE */
            if (media_ready()) control(SYNC);
            break;
        default: fail(5, 0x20, 0); break;
    }
}

static void command(uint16_t length)
{
    if (length != CBW_SIZE || le32(buffer) != 0x43425355u || (buffer[12] & 0x7fu) ||
        buffer[13] != 0 || buffer[14] == 0 || buffer[14] > 16) {
        recovery();
        return;
    }
    bot.tag = le32(buffer + 4);
    bot.residue = le32(buffer + 8);
    bot.host = !bot.residue ? NO_DATA : buffer[12] & 0x80u ? TO_HOST : FROM_HOST;
    bot.out_remaining = bot.host == FROM_HOST ? bot.residue : 0;
    bot.work = NONE;
    bot.second = bot.prefetched = false;
    bot.size = bot.blocks = 0;
    scsi(buffer + 15, buffer[14]);
}

static unsigned compare_blocks(unsigned count, bool *mismatch)
{
    unsigned done = 0;
    while (done < count && r02_sd_read(bot.lba + done, 1, verify_sector) == 1) {
        if (memcmp(buffer + done * R02_SECTOR_SIZE, verify_sector, R02_SECTOR_SIZE) != 0) {
            *mismatch = true;
            break;
        }
        ++done;
    }
    return done;
}

/* Release the USB lock across all card work. A reset can cancel the command
 * while DMA is active, so we check its generation before sending anything. */
static void run_media(uint32_t saved, void (*idle)(void))
{
    enum operation work = bot.work;
    unsigned count = chunk_blocks(), done = 0;
    bool ok = true, mismatch = false;
    bool prefetch = bot.phase == DATA_IN;
    bool queued = work == WRITE && bot.blocks > count;
    uint8_t *payload = chunk(prefetch ? !bot.second : bot.second);
    if (queued) {
        /* Accept the next OUT while committing this chunk. Only card-confirmed
         * sectors reduce residue, even when the next OUT finishes first. */
        bot.second = !bot.second;
        receive_chunk(bot.blocks - count);
        if (bot.phase == RECOVERY) {
            r02_msc_usb_unlock(saved);
            return;
        }
    }
    r02_msc_usb_unlock(saved);
    switch (work) {
        case READ: case VERIFY: done = r02_sd_read(bot.lba, count, payload); break;
        case WRITE: done = r02_sd_write(bot.lba, count, payload); break;
        case COMPARE: done = compare_blocks(count, &mismatch); break;
        case SYNC: ok = r02_sd_sync(); break;
        case START: ok = r02_reader_start(idle); break;
        case EJECT: ok = r02_reader_eject(); break;
        case PREVENT: r02_reader_prevent(bot.blocks != 0); break;
        default: break;
    }
    if (work >= READ && work <= COMPARE) {
        if (work == READ || work == WRITE) r02_reader_count(done, work == WRITE);
        else r02_reader_activity();
        if (done != count && !mismatch) r02_reader_io_error();
    } else if (!ok && work == SYNC) {
        r02_reader_io_error();
    }
    saved = r02_msc_usb_lock();
    if (bot.generation == events.generation) {
        progress();
        if ((work == WRITE || work == COMPARE) && done)
            bot.residue -= done * R02_SECTOR_SIZE;
        if (prefetch) {
            /* Defer even a short read until the previous IN completes. */
            bot.prefetched = true;
            bot.prefetched_blocks = (uint8_t)done;
        } else if (mismatch) {
            fail(0x0e, 0x1d, 0);
        } else if (work >= READ && work <= COMPARE && done != count) {
            if (queued) {
                r02_msc_usb_pause_out();
                events.out_done = false;
            }
            if (!r02_sd_inserted()) fail(2, 0x3a, 0);
            else if (work == WRITE) fail(3, 0x0c, 2);
            else fail(3, 0x11, 0);
        } else if (!ok) {
            if (work == SYNC || work == EJECT) fail(3, 0x0c, 2);
            else if (r02_reader_get_status()->state == R02_READER_EJECTED) fail(2, 0x3a, 0);
            else media_ready();
        } else if (work >= READ && work <= COMPARE) {
            bot.blocks -= count;
            bot.lba += count;
            if (work == READ) send_data((uint16_t)(done * R02_SECTOR_SIZE));
            else if (!bot.blocks) complete(PASSED);
            else if (work == COMPARE) receive_chunk(bot.blocks);
        } else {
            complete(PASSED);
        }
    }
    r02_msc_usb_unlock(saved);
}

void r02_msc_poll(void (*idle)(void))
{
    uint32_t saved = r02_msc_usb_lock();
    if (bot.generation != events.generation) {
        bot.generation = events.generation;
        bot.out_halted = bot.reset_required = bot.cbw_pending = false;
        bot.second = bot.prefetched = false;
        bot.recovery_cleared = 0;
        bot.phase = !events.configured ? OFF : events.reset ? RECOVERY : ARM;
        if (!events.reset) r02_reader_prevent(false);
    }
    uint8_t cleared = events.cleared;
    events.cleared = 0;
    if (cleared & OUT_CLEARED) bot.out_halted = false;
    if (bot.phase == RECOVERY) {
        if (bot.reset_required) {
            if (cleared & IN_CLEARED) r02_msc_usb_stall(R02_MSC_IN);
            if (cleared & OUT_CLEARED) r02_msc_usb_stall(R02_MSC_OUT);
        } else {
            bot.recovery_cleared |= cleared;
            if (bot.recovery_cleared == BOTH_CLEARED) bot.phase = ARM;
        }
    } else if (bot.phase == CLEAR_IN && (cleared & IN_CLEARED)) {
        send_status();
    } else if (bot.phase == CBW && (cleared & OUT_CLEARED) && !events.out_done) {
        bot.phase = ARM; /* CLEAR_FEATURE cancels the unfilled receive. */
    }
    if (bot.phase == ARM && !bot.out_halted && !bot.held && !bot.stop_requested) {
        bot.phase = CBW;
        if (!r02_msc_usb_receive(buffer, R02_MSC_PACKET)) recovery();
    }
    if (events.out_done && !bot.held) {
        events.out_done = false;
        bot.cbw_pending = false;
        progress();
        if (bot.phase == CBW) command(events.received);
        else if (bot.phase == DATA_OUT) {
            bot.out_remaining -= smaller(bot.out_remaining, events.received);
            if (events.received == bot.size) bot.phase = MEDIA;
            else complete(PHASE_ERROR);
        }
    }
    if (events.in_done) {
        events.in_done = false;
        progress();
        if (bot.phase == DATA_IN) {
            bot.residue -= bot.size;
            if (bot.work != READ || !bot.blocks) complete(PASSED);
            else if (!bot.prefetched) bot.phase = MEDIA;
            else {
                unsigned count = chunk_blocks();
                bot.prefetched = false;
                if (bot.prefetched_blocks != count) {
                    if (!r02_sd_inserted()) fail(2, 0x3a, 0);
                    else fail(3, 0x11, 0);
                } else {
                    bot.second = !bot.second;
                    bot.blocks -= count;
                    bot.lba += count;
                    send_data((uint16_t)(count * R02_SECTOR_SIZE));
                }
            }
        } else if (bot.phase == CSW) {
            if (bot.work >= READ && bot.work <= COMPARE) r02_reader_activity();
            if (bot.result == PHASE_ERROR) recovery();
            else bot.phase = ARM;
        }
    }
    if (bot.phase == MEDIA ||
        (bot.phase == DATA_IN && bot.work == READ && bot.blocks && !bot.prefetched))
        run_media(saved, idle);
    else r02_msc_usb_unlock(saved);
}
