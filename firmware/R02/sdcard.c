#include "sdcard.h"
#include "stm32g4xx_hal.h"

#define SD_CS GPIO_PIN_4
#define SD_SPI (GPIO_PIN_5 | GPIO_PIN_6 | GPIO_PIN_7)
#define SD_EN GPIO_PIN_6
#define SD_CD GPIO_PIN_7
#define SD_OE GPIO_PIN_9
#define SPI_CONFIG (SPI_CR1_MSTR | SPI_CR1_SSM | SPI_CR1_SSI)
#define SPI_DATA (*(volatile uint8_t *)&SPI1->DR)

enum { SD_RX_REQUEST = 10, SD_TX_REQUEST = 11, SPI_TIMEOUT = 10, TOKEN_TIMEOUT = 100, WRITE_TIMEOUT = 500 };
static const uint8_t dummy_tx = 0xff;
static uint8_t dummy_rx;
static bool powered, block_addressed;
static bool spi_fault;
static void (*service_key)(void);
static uint32_t serviced_at;

static void configure(GPIO_TypeDef *port, uint32_t pins, uint32_t mode)
{
    GPIO_InitTypeDef config = {
        .Pin = pins, .Mode = mode, .Pull = GPIO_NOPULL,
        .Speed = GPIO_SPEED_FREQ_HIGH, .Alternate = GPIO_AF5_SPI1,
    };
    HAL_GPIO_Init(port, &config);
}

bool r02_sd_inserted(void) { return (GPIOB->IDR & SD_CD) == 0; }

static bool within(uint32_t start, uint32_t timeout)
{
    return r02_sd_inserted() && HAL_GetTick() - start < timeout;
}

static void service_during_wait(void)
{
    uint32_t tick = HAL_GetTick();
    if (tick != serviced_at) {
        serviced_at = tick;
        service_key();
    }
}

static bool wait_spi(uint32_t mask, bool set)
{
    uint32_t start = HAL_GetTick();
    while (within(start, SPI_TIMEOUT))
        if (((SPI1->SR & mask) != 0) == set) return true;
    spi_fault = true;
    return false;
}

static uint8_t exchange(uint8_t value)
{
    if (!spi_fault && wait_spi(SPI_SR_TXE, true)) {
        SPI_DATA = value;
        if (wait_spi(SPI_SR_RXNE, true)) return SPI_DATA;
    }
    return 0xff;
}

static bool ready(uint32_t timeout)
{
    uint32_t start = HAL_GetTick();
    while (!spi_fault && within(start, timeout)) {
        if (exchange(0xff) == 0xff) return !spi_fault;
        service_during_wait();
    }
    return false;
}

static void deselect(void)
{
    GPIOA->BSRR = SD_CS;
    exchange(0xff); /* Release DO and give the card eight clocks with CS high. */
}

static bool select_card(void)
{
    GPIOA->BRR = SD_CS;
    exchange(0xff);
    return ready(WRITE_TIMEOUT);
}

static void stop_dma(void)
{
    SPI1->CR2 &= ~(SPI_CR2_RXDMAEN | SPI_CR2_TXDMAEN);
    DMA1_Channel1->CCR = 0;
    DMA1_Channel2->CCR = 0;
    DMA1->IFCR = DMA_IFCR_CGIF1 | DMA_IFCR_CGIF2;
}

void r02_sd_off(void)
{
    if (powered) {
        GPIOA->BSRR = SD_CS;
        stop_dma();
        SPI1->CR1 = 0;
        __HAL_RCC_SPI1_CLK_DISABLE();
        __HAL_RCC_DMA1_CLK_DISABLE();
        __HAL_RCC_DMAMUX1_CLK_DISABLE();
    }
    configure(GPIOB, SD_OE, GPIO_MODE_ANALOG);
    configure(GPIOA, SD_CS | SD_SPI, GPIO_MODE_ANALOG);
    GPIOB->BRR = SD_EN;
    configure(GPIOB, SD_EN, GPIO_MODE_OUTPUT_PP);
    configure(GPIOB, SD_CD, GPIO_MODE_INPUT);
    powered = false;
}

static bool delay(uint32_t duration, void (*idle)(void))
{
    uint32_t start = HAL_GetTick();
    while (within(start, duration)) idle();
    return r02_sd_inserted();
}

static bool power_on(void (*idle)(void))
{
    /* OE floats high through its external pull-up while the LDO ramps. */
    GPIOA->BSRR = SD_CS;
    configure(GPIOA, SD_CS, GPIO_MODE_OUTPUT_PP);
    configure(GPIOA, SD_SPI, GPIO_MODE_AF_PP);
    __HAL_RCC_SPI1_CLK_ENABLE();
    __HAL_RCC_DMA1_CLK_ENABLE();
    __HAL_RCC_DMAMUX1_CLK_ENABLE();
    __HAL_RCC_SPI1_FORCE_RESET();
    __HAL_RCC_SPI1_RELEASE_RESET();
    stop_dma();
    DMAMUX1_Channel0->CCR = SD_RX_REQUEST;
    DMAMUX1_Channel1->CCR = SD_TX_REQUEST;
    SPI1->CR2 = (7u << SPI_CR2_DS_Pos) | SPI_CR2_FRXTH;
    SPI1->CR1 = SPI_CONFIG | SPI_CR1_BR | SPI_CR1_SPE; /* 64 MHz / 256 */
    powered = true;
    spi_fault = false;
    GPIOB->BSRR = SD_EN;
    if (!delay(20, idle)) return false;
    GPIOB->BRR = SD_OE;
    configure(GPIOB, SD_OE, GPIO_MODE_OUTPUT_PP);
    return delay(2, idle);
}

static bool transfer(const uint8_t *tx, uint8_t *rx, unsigned size)
{
    DMA1_Channel1->CPAR = DMA1_Channel2->CPAR = (uintptr_t)&SPI1->DR;
    DMA1_Channel1->CMAR = (uintptr_t)(rx ? rx : &dummy_rx);
    DMA1_Channel2->CMAR = (uintptr_t)(tx ? tx : &dummy_tx);
    DMA1_Channel1->CNDTR = DMA1_Channel2->CNDTR = size;
    DMA1_Channel1->CCR = DMA_CCR_PL_1 | (rx ? DMA_CCR_MINC : 0) | DMA_CCR_EN;
    DMA1_Channel2->CCR = DMA_CCR_DIR | (tx ? DMA_CCR_MINC : 0) | DMA_CCR_EN;
    __DMB();
    SPI1->CR2 |= SPI_CR2_RXDMAEN | SPI_CR2_TXDMAEN;
    const uint32_t complete = DMA_ISR_TCIF1 | DMA_ISR_TCIF2;
    const uint32_t error = DMA_ISR_TEIF1 | DMA_ISR_TEIF2;
    uint32_t start = HAL_GetTick(), flags;
    do {
        flags = DMA1->ISR;
    } while (!(flags & error) && (flags & complete) != complete && within(start, SPI_TIMEOUT));
    bool ok = !(flags & error) && (flags & complete) == complete && wait_spi(SPI_SR_BSY, false);
    stop_dma();
    __DMB();
    if (!ok) spi_fault = true;
    return ok;
}

/* A command is framed while selected. CMD12 follows a data stream and has a stuff byte. */
static uint8_t command(uint8_t index, uint32_t arg)
{
    uint8_t bytes[] = {0x40u | index, arg >> 24, arg >> 16, arg >> 8, arg};
    uint8_t crc = 0;
    if (index != 12 && !ready(WRITE_TIMEOUT)) return 0xff;
    for (unsigned i = 0; i < sizeof(bytes); ++i) {
        crc ^= bytes[i];
        for (unsigned bit = 0; bit < 8; ++bit)
            crc = (uint8_t)((crc << 1) ^ ((crc & 0x80) ? 0x12 : 0));
        exchange(bytes[i]);
    }
    exchange(crc | 1u);
    if (index == 12) exchange(0xff);
    for (unsigned i = 0; i < 8; ++i) {
        uint8_t reply = exchange(0xff);
        if (!(reply & 0x80u)) return reply;
    }
    return 0xff;
}

static uint8_t run_command(uint8_t index, uint32_t arg, uint8_t *extra, unsigned length)
{
    uint8_t reply = select_card() ? command(index, arg) : 0xff;
    if (reply <= 1u)
        for (unsigned i = 0; i < length; ++i) extra[i] = exchange(0xff);
    deselect();
    return spi_fault ? 0xff : reply;
}

static uint16_t crc16(const uint8_t *data, unsigned size)
{
    uint16_t crc = 0;
    while (size--) {
        crc ^= (uint16_t)(*data++) << 8;
        for (unsigned bit = 0; bit < 8; ++bit)
            crc = (uint16_t)((crc << 1) ^ ((crc & 0x8000u) ? 0x1021u : 0));
    }
    return crc;
}

static bool receive_data(uint8_t *data, unsigned size)
{
    uint8_t token;
    uint32_t start = HAL_GetTick();
    do {
        token = exchange(0xff);
        if (token == 0xff) service_during_wait();
    } while (token == 0xff && !spi_fault && within(start, TOKEN_TIMEOUT));
    if (token != 0xfe || !transfer(NULL, data, size)) return false;
    uint16_t crc = (uint16_t)exchange(0xff) << 8;
    crc |= exchange(0xff);
    return !spi_fault && crc == crc16(data, size);
}

static uint64_t sector_count(const uint8_t *csd)
{
    switch (csd[0] >> 6) {
        case 0: {
            uint32_t size = ((csd[6] & 3u) << 10) | (csd[7] << 2) | (csd[8] >> 6);
            unsigned multiplier = ((csd[9] & 3u) << 1) | (csd[10] >> 7);
            uint32_t block_size = 1u << (csd[5] & 15u);
            return ((uint64_t)(size + 1) * block_size << (multiplier + 2)) / R02_SECTOR_SIZE;
        }
        case 1: {
            uint32_t size = ((csd[7] & 63u) << 16) | (csd[8] << 8) | csd[9];
            return (uint64_t)(size + 1) * 1024u;
        }
        default: return 0;
    }
}

static bool initialize(r02_sd_info *info, void (*idle)(void))
{
    for (unsigned i = 0; i < 10; ++i) exchange(0xff);
    uint32_t start = HAL_GetTick();
    while (run_command(0, 0, NULL, 0) != 1) {
        if (spi_fault || !within(start, 150)) return false;
        idle();
    }
    uint8_t answer[4];
    uint8_t r1 = run_command(8, 0x1aa, answer, sizeof(answer));
    bool v2 = r1 == 1;
    if (v2 ? (answer[2] != 1 || answer[3] != 0xaa) : r1 != 5) return false;
    start = HAL_GetTick();
    do {
        uint8_t app = run_command(55, 0, NULL, 0);
        if (app > 1) return false;
        r1 = run_command(41, v2 ? 0x40000000u : 0, NULL, 0);
        if (r1 > 1) return false;
        idle();
    } while (r1 == 1 && within(start, 1500));
    if (r1 || run_command(58, 0, answer, sizeof(answer)) != 0 ||
        !(answer[0] & 0x80u) || !(answer[1] & 0x30u)) return false;
    block_addressed = v2 && (answer[0] & 0x40u);
    if (run_command(59, 1, NULL, 0) != 0) return false; /* Enable command and data CRC. */
    if (!block_addressed && run_command(16, R02_SECTOR_SIZE, NULL, 0) != 0) return false;
    uint8_t csd[16];
    bool ok = select_card() && command(9, 0) == 0 && receive_data(csd, sizeof(csd));
    deselect();
    if (!ok || spi_fault) return false;
    uint64_t sectors = sector_count(csd);
    if (!sectors || (!block_addressed && sectors > UINT64_C(0x100000000) / R02_SECTOR_SIZE)) return false;
    SPI1->CR1 = SPI_CONFIG | SPI_CR1_BR_0;
    SPI1->CR1 |= SPI_CR1_SPE; /* 64 MHz / 4 */
    *info = (r02_sd_info){sectors, block_addressed, (csd[14] & 0x30u) != 0};
    return true;
}

bool r02_sd_open(r02_sd_info *info, void (*idle)(void))
{
    service_key = idle;
    if (r02_sd_inserted() && power_on(idle) && initialize(info, idle)) return true;
    r02_sd_off();
    return false;
}

static uint32_t address(uint32_t lba) { return block_addressed ? lba : lba * R02_SECTOR_SIZE; }

unsigned r02_sd_read(uint32_t lba, unsigned blocks, uint8_t *data)
{
    unsigned done = 0;
    if (powered && select_card() && command(18, address(lba)) == 0) {
        while (done < blocks && receive_data(data + done * R02_SECTOR_SIZE, R02_SECTOR_SIZE))
            ++done;
        if (command(12, 0) != 0 || !ready(WRITE_TIMEOUT)) done = 0;
    }
    if (powered) deselect();
    return done;
}

static bool send_data(const uint8_t *data)
{
    if (!ready(WRITE_TIMEOUT)) return false;
    exchange(0xfc);
    if (spi_fault || !transfer(data, NULL, R02_SECTOR_SIZE)) return false;
    uint16_t crc = crc16(data, R02_SECTOR_SIZE);
    exchange(crc >> 8);
    exchange(crc);
    uint32_t start = HAL_GetTick();
    while (!spi_fault && within(start, SPI_TIMEOUT)) {
        uint8_t reply = exchange(0xff);
        if (reply != 0xff) return (reply & 0x1fu) == 5u && ready(WRITE_TIMEOUT);
        service_during_wait();
    }
    return false;
}

bool r02_sd_sync(void)
{
    if (!powered) return false;
    bool ok = select_card() && command(13, 0) == 0 && exchange(0xff) == 0;
    deselect();
    return ok && !spi_fault;
}

unsigned r02_sd_write(uint32_t lba, unsigned blocks, const uint8_t *data)
{
    unsigned done = 0;
    if (powered && select_card() && command(25, address(lba)) == 0) {
        while (done < blocks && send_data(data + done * R02_SECTOR_SIZE))
            ++done;
        if (ready(WRITE_TIMEOUT)) {
            exchange(0xfdu);
            exchange(0xff);
            if (!ready(WRITE_TIMEOUT)) done = 0;
        } else {
            done = 0;
        }
    }
    if (powered) deselect();
    if (done && !r02_sd_sync()) done = 0;
    return done;
}
