#ifndef R02_LED_H
#define R02_LED_H

#include <stdint.h>

enum { R02_LED_PWM_HZ = 500, R02_LED_PWM_COUNTS = 1000 };
typedef enum {
    R02_LED_READER_OFF, R02_LED_READER_IDLE, R02_LED_READER_ACTIVE, R02_LED_READER_WARNING
} r02_led_reader_mode;

void r02_led_hold(uint8_t mode);
void r02_led_status(uint8_t state);
void r02_led_reader(r02_led_reader_mode mode);
uint16_t r02_led_step_ms(void);

#endif
