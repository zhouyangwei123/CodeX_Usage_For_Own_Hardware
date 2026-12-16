#include "paper.h"
#include "ink.h"
#include "protocol.h"
#include "stm32g4xx_hal.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>
#include <windows.h>

#define BANK_BASE 0x08040000u
#define BANK_SIZE (128u * 1024u)
#define PAGE_SIZE 2048u
#define LEGACY_NOTE_SLOT 0x0805d000u
#define SECOND_STARTUP_SLOT 0x0805b800u

FlashRegisters test_flash_registers = {FLASH_OPTR_DBANK, 0};
uint16_t test_flash_size = 256;
static bool unlocked;
static uint32_t torn_address;

HAL_StatusTypeDef HAL_FLASH_Unlock(void) { unlocked = true; return HAL_OK; }
HAL_StatusTypeDef HAL_FLASH_Lock(void) { unlocked = false; return HAL_OK; }

HAL_StatusTypeDef HAL_FLASHEx_Erase(FLASH_EraseInitTypeDef *erase, uint32_t *failed_page)
{
    assert(unlocked && erase->Banks == FLASH_BANK_2);
    assert(erase->TypeErase == FLASH_TYPEERASE_PAGES);
    assert((erase->Page>=52 && erase->Page<=61 && erase->NbPages==3) ||
           (erase->Page>=50 && erase->Page<52 && erase->NbPages==1));
    memset((void *)(uintptr_t)(BANK_BASE + PAGE_SIZE * erase->Page), 0xff, PAGE_SIZE * erase->NbPages);
    *failed_page = UINT32_MAX;
    return HAL_OK;
}

HAL_StatusTypeDef HAL_FLASH_Program(uint32_t mode, uint32_t address, uint64_t value)
{
    assert(unlocked && mode == FLASH_TYPEPROGRAM_DOUBLEWORD && address % 8u == 0);
    assert(address >= BANK_BASE && address + 8 <= BANK_BASE + BANK_SIZE);
    void *target = (void *)(uintptr_t)address;
    uint64_t prior;
    memcpy(&prior, target, sizeof(prior));
    assert(prior == UINT64_MAX);
    if (address == torn_address) {
        memcpy(target, &value, 4);
        return HAL_ERROR;
    }
    memcpy(target, &value, sizeof(value));
    return HAL_OK;
}

uint8_t protocol_send(uint8_t type, const uint8_t *data, uint8_t length)
{
    (void)type; (void)data; (void)length;
    return 1;
}

bool r02_panel_refresh(const uint8_t *data, void (*idle)(void))
{
    (void)data; (void)idle;
    return true;
}

int main(void)
{
    void *requested = (void *)(uintptr_t)BANK_BASE;
    void *bank = VirtualAlloc(requested, BANK_SIZE, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
    assert(bank == requested);
    memset(bank, 0xff, BANK_SIZE);

    uint8_t legacy[R02_IMAGE_SIZE], recorded_note[R02_IMAGE_SIZE];
    memset(legacy, 0x96, sizeof(legacy));
    uint8_t *note_slot = (uint8_t *)(uintptr_t)LEGACY_NOTE_SLOT;
    uint64_t header = ((uint64_t)r02_crc32(legacy, sizeof(legacy)) << 32) | 27u;
    uint64_t commit = 0x32544f4e324f3252ULL;
    memcpy(note_slot, &header, 8);
    memcpy(note_slot + 8, legacy, sizeof(legacy));
    memcpy(note_slot + 8 + sizeof(legacy), &commit, 8);
    assert(r02_memo_load(recorded_note) && memcmp(legacy, recorded_note, sizeof(legacy)) == 0);

    uint8_t original[R02_STARTUP_RECORD_SIZE], changed[R02_STARTUP_RECORD_SIZE];
    uint8_t loaded[R02_STARTUP_RECORD_SIZE];
    memset(original, 0x7e, sizeof(original));
    memset(changed, 0xce, sizeof(changed));
    assert(!r02_startup_load(loaded));
    assert(r02_startup_store(original));
    torn_address = SECOND_STARTUP_SLOT + 8 + sizeof(changed);
    assert(!r02_startup_store(changed));
    assert(r02_startup_load(loaded) && memcmp(original, loaded, sizeof(original)) == 0);

    torn_address = 0;
    assert(r02_startup_store(changed));
    assert(r02_startup_load(loaded) && memcmp(changed, loaded, sizeof(changed)) == 0);
    uint8_t *damaged = (uint8_t *)(uintptr_t)(SECOND_STARTUP_SLOT + 48);
    *damaged ^= 1;
    assert(r02_startup_load(loaded) && memcmp(original, loaded, sizeof(original)) == 0);
    assert(r02_memo_load(recorded_note) && memcmp(legacy, recorded_note, sizeof(legacy)) == 0);
    InkState game={0},check={0};
    uint8_t *unknown=(uint8_t *)(uintptr_t)(BANK_BASE+PAGE_SIZE*50);
    *unknown=0x45;assert(!ink_load(&check) && !ink_store(&game) && *unknown==0x45);
    *unknown=0xff;
    assert(!ink_load(&check));
    for(unsigned i=1;i<650;i++){
        game.cards=i;
        assert(ink_store(&game) && ink_load(&check) && check.cards==i);
    }
    torn_address=BANK_BASE+PAGE_SIZE*50+16*(649%256)+8;
    game.cards++;
    assert(!ink_store(&game) && ink_load(&check) && check.cards==649);
    torn_address=0;
    assert(ink_store(&game) && ink_load(&check) && check.cards==650);
    assert(r02_memo_load(recorded_note) && memcmp(legacy,recorded_note,sizeof(legacy))==0);
    puts("PASS isolated game log across erase boundaries and torn commits");
    assert(VirtualFree(bank, 0, MEM_RELEASE));
    puts("PASS startup flash readback, torn commit, corrupt slot fallback, and legacy note isolation");
    return 0;
}

bool r02_panel_fast(const uint8_t *bitmap,const uint8_t *old,void (*idle)(void))
{ (void)old; return r02_panel_refresh(bitmap,idle); }
