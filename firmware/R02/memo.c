#include "paper.h"
#include "stm32g4xx_hal.h"
#include <string.h>

/* The 256 KiB G474 maps Bank 2 at 0x08040000 in dual-bank mode.
 * Both records use two three-page slots. The note layout matches firmware 0.4. */
#define BANK2_BASE 0x08040000u
#define PAGE_SIZE 2048u
#define SLOT_PAGES 3u
#define STARTUP_FIRST_PAGE 52u
#define NOTE_FIRST_PAGE 58u

typedef struct {
    const unsigned first_page;
    const unsigned bytes;
    const uint64_t commit;
    uint32_t sequence;
    int active_slot;
} journal_t;

_Static_assert(STARTUP_FIRST_PAGE + 2u * SLOT_PAGES <= NOTE_FIRST_PAGE, "journal overlap");
_Static_assert(NOTE_FIRST_PAGE + 2u * SLOT_PAGES <= 64u, "journal outside bank");
_Static_assert(R02_IMAGE_SIZE % 8u == 0 && R02_STARTUP_RECORD_SIZE % 8u == 0, "journal alignment");
_Static_assert(16u + R02_STARTUP_RECORD_SIZE <= SLOT_PAGES * PAGE_SIZE, "journal capacity");

static uint8_t verify[R02_STARTUP_RECORD_SIZE];
static journal_t note = {NOTE_FIRST_PAGE, R02_IMAGE_SIZE, 0x32544f4e324f3252ULL, 0, -1};
static journal_t startup = {STARTUP_FIRST_PAGE, R02_STARTUP_RECORD_SIZE, 0x3254524154533252ULL, 0, -1};
static volatile bool reading, unreadable;

static bool compatible_flash(void)
{
    return (FLASH->OPTR & FLASH_OPTR_DBANK) != 0 &&
           (FLASH->OPTR & FLASH_OPTR_BFB2) == 0 &&
           *(const uint16_t *)FLASHSIZE_BASE == 256u;
}

static uint32_t slot_page(const journal_t *journal, unsigned slot)
{
    return journal->first_page + SLOT_PAGES * slot;
}

static uint32_t slot_base(const journal_t *journal, unsigned slot)
{
    return BANK2_BASE + PAGE_SIZE * slot_page(journal, slot);
}

bool r02_memo_ecc_fault(void)
{
    uint32_t status = FLASH->ECCR;
    if (!reading || (status & (FLASH_ECCR_ECCD | FLASH_ECCR_BK_ECC | FLASH_ECCR_SYSF_ECC)) !=
        (FLASH_ECCR_ECCD | FLASH_ECCR_BK_ECC))
        return false;
    unreadable = true;
    __HAL_FLASH_CLEAR_FLAG(FLASH_FLAG_ECCD);
    __DSB();
    return true;
}

/* Read commit first. Error detection covers an interrupted commit doubleword. */
static bool read_slot(const journal_t *journal, unsigned slot, uint8_t *data, uint32_t *sequence)
{
    uintptr_t base = slot_base(journal, slot);
    unreadable = false;
    reading = true;
    uint64_t commit = *(volatile const uint64_t *)(base + 8u + journal->bytes);
    __DSB();
    uint64_t header = 0;
    if (!unreadable && commit == journal->commit) {
        header = *(volatile const uint64_t *)base;
        for (unsigned offset = 0; !unreadable && offset < journal->bytes; offset += 8) {
            uint64_t value = *(volatile const uint64_t *)(base + 8 + offset);
            memcpy(data + offset, &value, sizeof(value));
        }
    }
    __DSB();
    reading = false;
    if (unreadable || commit != journal->commit ||
        (uint32_t)(header >> 32) != r02_crc32(data, journal->bytes))
        return false;
    *sequence = (uint32_t)header;
    return true;
}

static bool load(journal_t *journal, uint8_t *data)
{
    journal->active_slot = -1;
    journal->sequence = 0;
    if (!compatible_flash()) return false;
    if (read_slot(journal, 0, data, &journal->sequence)) journal->active_slot = 0;
    uint32_t second_sequence;
    if (read_slot(journal, 1, verify, &second_sequence) &&
        (journal->active_slot < 0 || (int32_t)(second_sequence - journal->sequence) > 0)) {
        memcpy(data, verify, journal->bytes);
        journal->active_slot = 1;
        journal->sequence = second_sequence;
    }
    return journal->active_slot >= 0;
}

static bool store(journal_t *journal, const uint8_t *data)
{
    if (!compatible_flash() || HAL_FLASH_Unlock() != HAL_OK) return false;
    unsigned slot = journal->active_slot == 0 ? 1u : 0u;
    uint32_t base = slot_base(journal, slot), sequence = journal->sequence + 1u, failed_page;
    uint64_t header = ((uint64_t)r02_crc32(data, journal->bytes) << 32) | sequence;
    FLASH_EraseInitTypeDef erase = {
        .TypeErase = FLASH_TYPEERASE_PAGES,
        .Banks = FLASH_BANK_2,
        .Page = slot_page(journal, slot),
        .NbPages = SLOT_PAGES,
    };
    __HAL_FLASH_CLEAR_FLAG(FLASH_FLAG_SR_ERRORS);
    bool ok = HAL_FLASHEx_Erase(&erase, &failed_page) == HAL_OK &&
        HAL_FLASH_Program(FLASH_TYPEPROGRAM_DOUBLEWORD, base, header) == HAL_OK;
    for (unsigned offset = 0; ok && offset < journal->bytes; offset += 8) {
        uint64_t value;
        memcpy(&value, data + offset, sizeof(value));
        if (value != UINT64_MAX)
            ok = HAL_FLASH_Program(FLASH_TYPEPROGRAM_DOUBLEWORD, base + 8 + offset, value) == HAL_OK;
    }
    if (ok)
        ok = HAL_FLASH_Program(FLASH_TYPEPROGRAM_DOUBLEWORD,
                               base + 8u + journal->bytes, journal->commit) == HAL_OK;
    HAL_FLASH_Lock();
    uint32_t stored_sequence;
    if (!ok || !read_slot(journal, slot, verify, &stored_sequence) || stored_sequence != sequence ||
        memcmp(data, verify, journal->bytes) != 0)
        return false;
    journal->sequence = sequence;
    journal->active_slot = slot;
    return true;
}

bool r02_memo_load(uint8_t *data) { return load(&note, data); }
bool r02_memo_store(const uint8_t *data) { return store(&note, data); }
bool r02_startup_load(uint8_t *data) { return load(&startup, data); }
bool r02_startup_store(const uint8_t *data) { return store(&startup, data); }
