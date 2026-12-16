#include "led.h"
#include <stdbool.h>

enum {
    HALF_PHASE = 1000,
    FULL_PHASE = 2 * HALF_PHASE,
    WORKING_PERIOD_MS = 500,
    PEAK_DUTY = R02_LED_PWM_COUNTS / 2,
    HOST_RUNNING = 2,
    HOST_WAITING = 3,
    STATUS_TIMEOUT_MS = 6000,
    WAITING_FLAG = 0x8000,
    TIMEOUT_MASK = WAITING_FLAG - 1
};

static uint16_t phase;
static volatile uint8_t hold;
void r02_led_hold(uint8_t mode) { hold = mode; }
/* Main publishes the mode and remaining time in a single store. SysTick ticks the lease. */
static volatile uint16_t status_timer;
static volatile r02_led_reader_mode reader_mode;

void r02_led_reader(r02_led_reader_mode mode) { reader_mode = mode; }

void r02_led_status(uint8_t state)
{
    switch (state) {
        case HOST_RUNNING: status_timer = STATUS_TIMEOUT_MS; break;
        case HOST_WAITING: status_timer = WAITING_FLAG | STATUS_TIMEOUT_MS; break;
        default: status_timer = 0; break;
    }
}

uint16_t r02_led_step_ms(void)
{
    uint16_t timer = status_timer;
    bool active = (timer & TIMEOUT_MASK) != 0;
    bool waiting = active && (timer & WAITING_FLAG) != 0;
    if (active) status_timer = timer - 1;
    r02_led_reader_mode reader = reader_mode;
    if (reader != R02_LED_READER_OFF) {
        active = reader == R02_LED_READER_ACTIVE;
        waiting = reader == R02_LED_READER_WARNING;
    }

    if (hold && reader == R02_LED_READER_OFF) {
        if (hold == 1) return R02_LED_PWM_COUNTS;
        waiting = false; active = true;
    }
    /* Keep the waveform phase when the host refreshes status or changes speed. */
    phase += active && !waiting ? FULL_PHASE / WORKING_PERIOD_MS : 1;
    if (phase >= FULL_PHASE) phase -= FULL_PHASE;
    if (waiting) return PEAK_DUTY;

    uint32_t ramp = phase <= HALF_PHASE ? phase : FULL_PHASE - phase;
    const uint32_t scale = HALF_PHASE * HALF_PHASE * HALF_PHASE / PEAK_DUTY;
    /* Smoothstep brings the slope to zero at both ends of the ramp. */
    return (uint16_t)((ramp * ramp * (3u * HALF_PHASE - 2u * ramp) + scale / 2u) / scale);
}
