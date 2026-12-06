#include "stm32g4xx_hal.h"
#include "usb_device.h"
#include "firmware_image.h"
#include "firmware_update.h"
#include "led.h"
#include "paper.h"
#include "protocol.h"
#include <string.h>

#ifndef R02_VERSION_MINOR
#define R02_VERSION_MINOR 8u
#endif

__attribute__((section(".image_header"), used))
const uint32_t r02_application_header[8] = {
  NMT_APP_MAGIC, NMT_LAYOUT, NMT_APP_BASE, 0xFFFFFFFFu, 0xFFFFFFFFu,
  R02_VERSION_MINOR, NMT_TARGET, 0u
};

extern PCD_HandleTypeDef hpcd_USB_FS;
static volatile bool led_started;

void SysTick_Handler(void)
{
  HAL_IncTick();
  if (led_started) TIM2->CCR2 = r02_led_step_ms();
}

/* Dispatch the full-speed USB device interrupt. */
void USB_LP_IRQHandler(void) { HAL_PCD_IRQHandler(&hpcd_USB_FS); }

void app_on_sof(void) { }

static void recover_after_fault(void)
{
  __disable_irq();
  volatile uint32_t *flag = (volatile uint32_t *)NMT_REQUEST_ADDR;
  flag[0] = NMT_REQUEST_MAGIC;
  flag[1] = ~NMT_REQUEST_MAGIC;
  __DSB();
  NVIC_SystemReset();
}

void NMI_Handler(void)
{
  if (!r02_memo_ecc_fault()) recover_after_fault();
}

void HardFault_Handler(void) { recover_after_fault(); }

/* Keep both switched supplies off if clock or USB initialization fails. */
void Error_Handler(void)
{
  __disable_irq();
  for (;;) __NOP();
}

/* Run the core at HSI16 and enable USB SOF calibration of the 48 MHz oscillator. */
void SystemClock_Config(void)
{
  RCC_OscInitTypeDef osc = {0};
  RCC_ClkInitTypeDef clocks = {0};
  osc.OscillatorType = RCC_OSCILLATORTYPE_HSI | RCC_OSCILLATORTYPE_HSI48;
  osc.HSIState = RCC_HSI_ON;
  osc.HSICalibrationValue = RCC_HSICALIBRATION_DEFAULT;
  osc.HSI48State = RCC_HSI48_ON;
  osc.PLL.PLLState = RCC_PLL_NONE;
  if (HAL_RCC_OscConfig(&osc) != HAL_OK) Error_Handler();
  clocks.ClockType = RCC_CLOCKTYPE_SYSCLK | RCC_CLOCKTYPE_HCLK |
                     RCC_CLOCKTYPE_PCLK1 | RCC_CLOCKTYPE_PCLK2;
  clocks.SYSCLKSource = RCC_SYSCLKSOURCE_HSI;
  clocks.AHBCLKDivider = RCC_SYSCLK_DIV1;
  clocks.APB1CLKDivider = RCC_HCLK_DIV1;
  clocks.APB2CLKDivider = RCC_HCLK_DIV1;
  if (HAL_RCC_ClockConfig(&clocks, FLASH_LATENCY_0) != HAL_OK) Error_Handler();
  __HAL_RCC_CRS_CLK_ENABLE();
  RCC_CRSInitTypeDef crs = {0};
  crs.Prescaler = RCC_CRS_SYNC_DIV1;
  crs.Source = RCC_CRS_SYNC_SOURCE_USB;
  crs.Polarity = RCC_CRS_SYNC_POLARITY_RISING;
  crs.ReloadValue = __HAL_RCC_CRS_RELOADVALUE_CALCULATE(48000000u, 1000u);
  crs.ErrorLimitValue = RCC_CRS_ERRORLIMIT_DEFAULT;
  crs.HSI48CalibrationValue = RCC_CRS_HSI48CALIBRATION_DEFAULT;
  HAL_RCCEx_CRSConfig(&crs);
}

/* The R0.2 LED anode is driven by PA1, using TIM2_CH2 (AF1). */
static void start_led_pwm(void)
{
  __HAL_RCC_TIM2_CLK_ENABLE();
  TIM2->CR1 = TIM_CR1_ARPE;
  /* APB1 is undivided, so TIM2 uses the configured HSI clock. */
  TIM2->PSC = HSI_VALUE / (R02_LED_PWM_HZ * R02_LED_PWM_COUNTS) - 1u;
  TIM2->ARR = R02_LED_PWM_COUNTS - 1u;
  TIM2->CCR2 = 0;
  TIM2->CCMR1 = TIM_CCMR1_OC2M_2 | TIM_CCMR1_OC2M_1 | TIM_CCMR1_OC2PE;
  TIM2->CCER = TIM_CCER_CC2E;
  TIM2->EGR = TIM_EGR_UG;
  GPIO_InitTypeDef led = {
    .Pin = GPIO_PIN_1,
    .Mode = GPIO_MODE_AF_PP,
    .Speed = GPIO_SPEED_FREQ_LOW,
    .Alternate = GPIO_AF1_TIM2,
  };
  HAL_GPIO_Init(GPIOA, &led);
  TIM2->CR1 |= TIM_CR1_CEN;
  led_started = true;
}

/* Format the same 12 hexadecimal digits as the USB CDC descriptor. */
static void usb_identity(uint8_t *out)
{
  static const char hex[] = "0123456789ABCDEF";
  const uint32_t *uid = (const uint32_t *)UID_BASE;
  uint32_t first = uid[0] + uid[2];
  uint32_t second = uid[1];
  for (unsigned i = 0; i < 8; ++i) out[i] = hex[(first >> (28u - 4u*i)) & 15u];
  for (unsigned i = 0; i < 4; ++i) out[8u+i] = hex[(second >> (28u - 4u*i)) & 15u];
}

/* Send INFO, including the legacy 24-byte prefix and the R0.2 USB identity. */
static void send_info(void)
{
  uint8_t info[37] = {0, R02_VERSION_MINOR, 1, 0, 0, 1};
  uint32_t uptime = HAL_GetTick() / 1000u;
  info[6] = (uint8_t)uptime;
  info[7] = (uint8_t)(uptime >> 8);
  memcpy(info + 8, "B-EPAPER-R02", 12);
  usb_identity(info + 24);
  info[36] = 1u; /* Bit 0: editable, persistent startup page. */
  protocol_send(MSG_INFO, info, sizeof(info));
}

/* Dispatch a validated CDC frame on the main loop. */
void app_on_message(uint8_t type, const uint8_t *payload, uint8_t length)
{
  if (type == MSG_CFG_REQ && length == 0) send_info();
  else if (type == MSG_PING && length == 4) protocol_send(MSG_PONG, payload, length);
  else if (type == MSG_ENTER_DFU) firmware_update_request(payload, length);
  else if (type == MSG_STATUS && length >= 1) r02_led_status(payload[0]);
  else r02_pages_message(type, payload, length);
}

/* Keep USB and the key responsive while the panel controller is busy. */
static void service(void)
{
  protocol_process();
  protocol_tx_poll();
  firmware_update_poll();
  r02_pages_key((GPIOA->IDR & GPIO_PIN_0) == 0, HAL_GetTick());
}

int main(void)
{
  HAL_Init();
  __HAL_RCC_PWR_CLK_ENABLE();
  __HAL_RCC_SYSCFG_CLK_ENABLE();
  __HAL_RCC_GPIOA_CLK_ENABLE();
  __HAL_RCC_GPIOB_CLK_ENABLE();
  GPIO_InitTypeDef outputs = {0};
  outputs.Mode = GPIO_MODE_OUTPUT_PP;
  outputs.Speed = GPIO_SPEED_FREQ_LOW;
  outputs.Pin = GPIO_PIN_6 | GPIO_PIN_11;
  HAL_GPIO_WritePin(GPIOB, outputs.Pin, GPIO_PIN_RESET);
  HAL_GPIO_Init(GPIOB, &outputs);
  GPIO_InitTypeDef key = {0};
  key.Pin = GPIO_PIN_0;
  key.Mode = GPIO_MODE_INPUT;
  key.Pull = GPIO_PULLUP;
  HAL_GPIO_Init(GPIOA, &key);
  SystemClock_Config();
  start_led_pwm();
  protocol_init();
  r02_pages_init();
  MX_USB_Device_Init();
  for (;;) {
    service();
    r02_pages_poll(HAL_GetTick(), service);
  }
}
