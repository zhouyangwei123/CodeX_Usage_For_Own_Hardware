#include "stm32g4xx_hal.h"
#include "usb_device.h"
#include "firmware_image.h"
#include "firmware_update.h"
#include "led.h"
#include "paper.h"
#include "protocol.h"
#include "reader.h"
#include "usb_msc.h"
#include "usb_r02.h"
#include <string.h>

#ifndef R02_VERSION_MINOR
#define R02_VERSION_MINOR 14u
#endif

__attribute__((section(".image_header"), used))
const uint32_t r02_application_header[8] = {
  NMT_APP_MAGIC, NMT_LAYOUT, NMT_APP_BASE, 0xFFFFFFFFu, 0xFFFFFFFFu,
  R02_VERSION_MINOR, NMT_TARGET, 0u
};

extern PCD_HandleTypeDef hpcd_USB_FS;
static volatile bool led_started;
static bool exit_reader;
static uint8_t enter_reader;
static uint32_t requested_at;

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
  r02_sd_off();
  __disable_irq();
  for (;;) __NOP();
}

/* Run the core and peripheral buses at 64 MHz. USB keeps its own HSI48 and CRS. */
void SystemClock_Config(void)
{
  RCC_OscInitTypeDef osc = {0};
  RCC_ClkInitTypeDef clocks = {0};
  if (HAL_PWREx_ControlVoltageScaling(PWR_REGULATOR_VOLTAGE_SCALE1) != HAL_OK) Error_Handler();
  osc.OscillatorType = RCC_OSCILLATORTYPE_HSI | RCC_OSCILLATORTYPE_HSI48;
  osc.HSIState = RCC_HSI_ON;
  osc.HSICalibrationValue = RCC_HSICALIBRATION_DEFAULT;
  osc.HSI48State = RCC_HSI48_ON;
  osc.PLL.PLLState = RCC_PLL_ON;
  osc.PLL.PLLSource = RCC_PLLSOURCE_HSI;
  osc.PLL.PLLM = RCC_PLLM_DIV1;
  osc.PLL.PLLN = 8;
  osc.PLL.PLLP = RCC_PLLP_DIV2;
  osc.PLL.PLLQ = RCC_PLLQ_DIV2;
  osc.PLL.PLLR = RCC_PLLR_DIV2;
  if (HAL_RCC_OscConfig(&osc) != HAL_OK) Error_Handler();
  clocks.ClockType = RCC_CLOCKTYPE_SYSCLK | RCC_CLOCKTYPE_HCLK |
                     RCC_CLOCKTYPE_PCLK1 | RCC_CLOCKTYPE_PCLK2;
  clocks.SYSCLKSource = RCC_SYSCLKSOURCE_PLLCLK;
  clocks.AHBCLKDivider = RCC_SYSCLK_DIV1;
  clocks.APB1CLKDivider = RCC_HCLK_DIV1;
  clocks.APB2CLKDivider = RCC_HCLK_DIV1;
  if (HAL_RCC_ClockConfig(&clocks, FLASH_LATENCY_2) != HAL_OK) Error_Handler();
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
  /* APB1 is undivided, so TIM2 uses PCLK1 directly. */
  TIM2->PSC = HAL_RCC_GetPCLK1Freq() / (R02_LED_PWM_HZ * R02_LED_PWM_COUNTS) - 1u;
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
  info[36] = 31u; /* startup, offline game, reader, adventure and page controls */
  protocol_send(MSG_INFO, info, sizeof(info));
}

/* Dispatch a validated CDC frame on the main loop. */
void app_on_message(uint8_t type, const uint8_t *payload, uint8_t length)
{
  if (enter_reader) return; /* drain ACK before disconnect */
  if (type == MSG_CFG_REQ && length == 0) send_info();
  else if (type == MSG_PING && length == 4) protocol_send(MSG_PONG, payload, length);
  else if (type == MSG_ENTER_DFU) firmware_update_request(payload, length);
  else if (type == MSG_STATUS && length >= 1) r02_led_status(payload[0]);
  else {
    r02_pages_message(type, payload, length);
    if (type == MSG_READER_ENTER) {
      enter_reader = r02_pages_take_reader_start();
      requested_at = HAL_GetTick();
    }
  }
}

uint32_t r02_reader_now(void) { return HAL_GetTick(); }

static void service_key(void)
{
  r02_pages_key((GPIOA->IDR & GPIO_PIN_0) == 0, HAL_GetTick());
  if (r02_pages_take_long_press()) exit_reader = true;
}

static void service_cdc(void)
{
  r02_pages_set_online(r02_usb_cdc_connected());
  protocol_process();
  protocol_tx_poll();
  firmware_update_poll();
  service_key();
}

static void disconnect_delay(uint32_t since)
{
  while (HAL_GetTick() - since < 120u) service_key();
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
  outputs.Pin = GPIO_PIN_11;
  HAL_GPIO_WritePin(GPIOB, outputs.Pin, GPIO_PIN_RESET);
  HAL_GPIO_Init(GPIOB, &outputs);
  GPIO_InitTypeDef key = {0};
  key.Pin = GPIO_PIN_0;
  key.Mode = GPIO_MODE_INPUT;
  key.Pull = GPIO_PULLUP;
  HAL_GPIO_Init(GPIOA, &key);
  r02_sd_off();
  SystemClock_Config();
  start_led_pwm();
  protocol_init();
  r02_pages_init();
  MX_USB_Device_Init();
  bool reader = false, leaving = false, probe = false, preparing = false;
  uint32_t probe_started=0;
  for (;;) {
    if (reader) {
      service_key();
      if (exit_reader || (preparing && (r02_reader_get_status()->state==R02_READER_EJECTED ||
          (r02_reader_get_status()->state!=R02_READER_READY && HAL_GetTick()-probe_started>20000u))) || (probe && HAL_GetTick()-probe_started >= 12000u)) {
        exit_reader = probe = false;
        leaving = true;
        r02_msc_request_stop();
      }
      r02_reader_poll(leaving, service_key);
      if (leaving && r02_msc_can_stop()) {
        r02_usb_stop();
        uint32_t disconnected = HAL_GetTick();
        r02_reader_leave();
        disconnect_delay(disconnected);
        protocol_init();
        MX_USB_Device_Init();
        r02_pages_set_reader(false);
        r02_pages_resume();
        reader = leaving = exit_reader = false;
      }
    } else {
      service_cdc();
      if (enter_reader) {
        if (!r02_usb_cdc_connected()) { enter_reader=0; continue; }
        if (HAL_GetTick()-requested_at < 180u) continue;
        preparing=enter_reader==3u;
        probe=enter_reader==2u;
        enter_reader=0;
        r02_reader_probe(probe);
        r02_pages_set_reader(true);
        r02_usb_stop();
        uint32_t disconnected = HAL_GetTick();
        r02_reader_enter(service_key);
        disconnect_delay(disconnected);
        r02_usb_start_msc();
        probe_started=HAL_GetTick();
        reader = true;
      } else {
        r02_pages_poll(HAL_GetTick(), service_cdc);
      }
    }
  }
}
