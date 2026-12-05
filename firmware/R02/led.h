#ifndef R02_LED_H
#define R02_LED_H

#include <stdint.h>

enum { R02_LED_PWM_HZ = 1000, R02_LED_PWM_COUNTS = 1000 };

void r02_led_status(uint8_t state);
uint16_t r02_led_step_ms(void);

#endif
