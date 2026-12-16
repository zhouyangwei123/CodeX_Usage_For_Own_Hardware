#include "paper.h"
#include "stm32g4xx_hal.h"

#define PANEL_CS GPIO_PIN_0
#define PANEL_DC GPIO_PIN_1
#define PANEL_RESET GPIO_PIN_2
#define PANEL_BUSY GPIO_PIN_10
#define PANEL_ENABLE GPIO_PIN_11
#define PANEL_SPI (GPIO_PIN_13 | GPIO_PIN_15)

/* 1.54" V2 full-refresh waveform from Waveshare's EPD_1in54_V2.c.
 * See Waveshare-NOTICE.txt for attribution and license. */
static const uint8_t full_lut[159] = {
    0x80, 0x48, 0x40, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x40, 0x48, 0x80, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x80, 0x48, 0x40, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x40, 0x48, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0a, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x08, 0x01, 0x00, 0x08, 0x01, 0x00, 0x02, 0x0a, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x22, 0x22, 0x22, 0x22, 0x22, 0x22, 0x00, 0x00, 0x00, 0x22, 0x17, 0x41, 0x00, 0x32, 0x20,
};

/* Waveshare EPD_1in54_V2.c partial LUT. See Waveshare-NOTICE.txt. */
static const uint8_t partial_lut[159] = {
0x0,0x40,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x80,0x80,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x40,0x40,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x80,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0xF,0x0,0x0,0x0,0x0,0x0,0x0,
0x1,0x1,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x0,0x0,0x0,0x0,0x0,0x0,0x0,
0x22,0x22,0x22,0x22,0x22,0x22,0x0,0x0,0x0,
0x02,0x17,0x41,0xB0,0x32,0x28,
};

static void pins(uint32_t mask, uint32_t mode, uint32_t pull)
{
    GPIO_InitTypeDef config = {0};
    config.Pin = mask;
    config.Mode = mode;
    config.Pull = pull;
    config.Speed = GPIO_SPEED_FREQ_LOW;
    config.Alternate = GPIO_AF5_SPI2;
    HAL_GPIO_Init(GPIOB, &config);
}

static void write_pin(uint16_t pin, bool high)
{
    HAL_GPIO_WritePin(GPIOB, pin, high ? GPIO_PIN_SET : GPIO_PIN_RESET);
}

static bool busy(void) { return (GPIOB->IDR & PANEL_BUSY) != 0; }

static bool wait_busy(bool high, uint32_t timeout, void (*idle)(void))
{
    uint32_t start = HAL_GetTick();
    do {
        if (busy() == high) return true;
        idle();
    } while (HAL_GetTick() - start < timeout);
    return false;
}

static bool busy_pulse(uint32_t high_timeout, void (*idle)(void))
{
    return wait_busy(true, 120, idle) && wait_busy(false, high_timeout, idle);
}

static void wait_ms(uint32_t delay, void (*idle)(void))
{
    uint32_t start = HAL_GetTick();
    while (HAL_GetTick() - start < delay) idle();
}

static bool wait_spi(uint32_t mask, bool set)
{
    uint32_t start = HAL_GetTick();
    do {
        if (((SPI2->SR & mask) != 0) == set) return true;
    } while (HAL_GetTick() - start < 10u);
    return false;
}

static bool transfer(bool data, const uint8_t *bytes, size_t length)
{
    write_pin(PANEL_DC, data);
    write_pin(PANEL_CS, false);
    while (length && wait_spi(SPI_SR_TXE, true)) {
        *(volatile uint8_t *)&SPI2->DR = *bytes++;
        --length;
    }
    bool idle = wait_spi(SPI_SR_BSY, false);
    write_pin(PANEL_CS, true);
    return length == 0 && idle;
}

static bool command(uint8_t code, const uint8_t *data, size_t length)
{
    return !busy() && transfer(false, &code, 1) && (!length || transfer(true, data, length));
}

static void panel_off(void)
{
    SPI2->CR1 = 0;
    pins(PANEL_SPI | PANEL_CS | PANEL_DC | PANEL_RESET, GPIO_MODE_INPUT, GPIO_NOPULL);
    write_pin(PANEL_ENABLE, false);
    __HAL_RCC_SPI2_CLK_DISABLE();
}

static bool load_controller(void (*idle)(void), const uint8_t *lut)
{
    return wait_busy(false, 500, idle) && command(0x12, NULL, 0) && busy_pulse(500, idle)
        && command(0x01, (const uint8_t[]){199, 0, 1}, 3)
        && command(0x11, (const uint8_t[]){1}, 1)
        && command(0x44, (const uint8_t[]){0, 24}, 2)
        && command(0x45, (const uint8_t[]){199, 0, 0, 0}, 4)
        && command(0x3c, (const uint8_t[]){1}, 1)
        && command(0x18, (const uint8_t[]){0x80}, 1)
        && command(0x22, (const uint8_t[]){0xb1}, 1)
        && command(0x20, NULL, 0) && busy_pulse(1000, idle)
        && command(0x32, lut, 153) && wait_busy(false, 500, idle)
        && command(0x3f, lut + 153, 1)
        && command(0x03, lut + 154, 1)
        && command(0x04, lut + 155, 3)
        && command(0x2c, lut + 158, 1);
}

static bool write_plane(uint8_t plane, const uint8_t *bitmap)
{
    return command(0x4e, (const uint8_t[]){0}, 1)
        && command(0x4f, (const uint8_t[]){199, 0}, 2)
        && command(plane, bitmap, R02_IMAGE_SIZE);
}

static bool paint(const uint8_t *bitmap, const uint8_t *old, void (*idle)(void))
{
    pins(PANEL_BUSY, GPIO_MODE_INPUT, GPIO_PULLDOWN);
    if (busy()) return false;
    write_pin(PANEL_RESET, false);
    pins(PANEL_RESET, GPIO_MODE_OUTPUT_PP, GPIO_NOPULL);
    write_pin(PANEL_ENABLE, true);
    wait_ms(20, idle);
    write_pin(PANEL_CS, true);
    write_pin(PANEL_DC, false);
    pins(PANEL_CS | PANEL_DC, GPIO_MODE_OUTPUT_PP, GPIO_NOPULL);
    __HAL_RCC_SPI2_CLK_ENABLE();
    /* APB1 is 64 MHz. BR=3 divides it by 16 for the 4 MHz panel bus. */
    SPI2->CR1 = SPI_CR1_MSTR | SPI_CR1_SSM | SPI_CR1_SSI | SPI_CR1_BR_0 | SPI_CR1_BR_1 |
        SPI_CR1_BIDIMODE | SPI_CR1_BIDIOE;
    SPI2->CR2 = (7u << SPI_CR2_DS_Pos) | SPI_CR2_FRXTH;
    pins(PANEL_SPI, GPIO_MODE_AF_PP, GPIO_NOPULL);
    SPI2->CR1 |= SPI_CR1_SPE;
    write_pin(PANEL_RESET, true);

    /* Panel supply is off between updates. Restore the old plane explicitly. */
    bool ok = load_controller(idle, old ? partial_lut : full_lut);
    if (ok && old) {
        ok = command(0x37,(const uint8_t[]){0,0,0,0,0,0x40,0,0,0,0},10)
            && command(0x3c,(const uint8_t[]){0x80},1)
            && command(0x22,(const uint8_t[]){0xc0},1)
            && command(0x20,NULL,0) && busy_pulse(1000,idle);
    }
    ok = ok && write_plane(0x26, old ? old : bitmap) && write_plane(0x24, bitmap)
        && command(0x22, (const uint8_t[]){old ? 0xcf : 0xc7}, 1) && command(0x20, NULL, 0)
        && busy_pulse(9000, idle) && command(0x10, (const uint8_t[]){1}, 1);
    if (ok) wait_ms(120, idle);
    panel_off();
    return ok;
}

bool r02_panel_refresh(const uint8_t *bitmap, void (*idle)(void))
{
    return paint(bitmap,NULL,idle);
}
bool r02_panel_fast(const uint8_t *bitmap,const uint8_t *old,void (*idle)(void))
{
    return paint(bitmap,old,idle);
}
