#ifndef R02_FLASH_TEST_HAL_H
#define R02_FLASH_TEST_HAL_H

#include <stdint.h>

typedef enum { HAL_OK, HAL_ERROR } HAL_StatusTypeDef;
typedef struct { uint32_t OPTR, ECCR; } FlashRegisters;
typedef struct { uint32_t TypeErase, Banks, Page, NbPages; } FLASH_EraseInitTypeDef;

extern FlashRegisters test_flash_registers;
extern uint16_t test_flash_size;
#define FLASH (&test_flash_registers)
#define FLASHSIZE_BASE ((uintptr_t)&test_flash_size)
#define FLASH_OPTR_DBANK (1u << 22)
#define FLASH_OPTR_BFB2 (1u << 20)
#define FLASH_ECCR_ECCD (1u << 31)
#define FLASH_ECCR_BK_ECC (1u << 19)
#define FLASH_ECCR_SYSF_ECC (1u << 20)
#define FLASH_FLAG_ECCD FLASH_ECCR_ECCD
#define FLASH_FLAG_SR_ERRORS 0
#define FLASH_TYPEERASE_PAGES 1u
#define FLASH_TYPEPROGRAM_DOUBLEWORD 1u
#define FLASH_BANK_2 2u
#define __HAL_FLASH_CLEAR_FLAG(value) ((void)(value))
#define __DSB() ((void)0)

HAL_StatusTypeDef HAL_FLASH_Unlock(void);
HAL_StatusTypeDef HAL_FLASH_Lock(void);
HAL_StatusTypeDef HAL_FLASHEx_Erase(FLASH_EraseInitTypeDef *erase, uint32_t *failed_page);
HAL_StatusTypeDef HAL_FLASH_Program(uint32_t mode, uint32_t address, uint64_t value);
#endif
