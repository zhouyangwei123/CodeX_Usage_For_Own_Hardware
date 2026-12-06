#include "led.h"
#include <assert.h>
#include <stdio.h>

int main(void)
{
    uint16_t waveform[2001] = {0};
    for (unsigned ms = 1; ms <= 2000; ++ms) {
        waveform[ms] = r02_led_step_ms();
        assert(waveform[ms] <= 500);
        if (ms <= 1000)
            assert(waveform[ms] >= waveform[ms - 1]);
        else
            assert(waveform[ms] <= waveform[ms - 1]);
    }
    assert(waveform[500] == 250);
    assert(waveform[1000] == 500);
    assert(waveform[1500] == 250);
    assert(waveform[2000] == 0);
    for (unsigned ms = 1; ms <= 2000; ++ms)
        assert(r02_led_step_ms() == waveform[ms]);
    puts("PASS default LED breathes from 0 to 50% and back every 2000 ms");

    const unsigned workingStep = 4;
    r02_led_status(2);
    for (unsigned ms = 1; ms <= 2000; ++ms) {
        if (ms == 347 || ms == 1372) r02_led_status(2);
        uint16_t expected = waveform[(workingStep * ms) % 2000];
        uint16_t duty = r02_led_step_ms();
        if (duty != expected) {
            fprintf(stderr, "FAIL working LED at %u ms: got %u, expected %u\n", ms, (unsigned)duty, (unsigned)expected);
            return 1;
        }
    }
    puts("PASS working LED breathes every 500 ms without restarting on status refresh");

    r02_led_status(1);
    for (unsigned ms = 1; ms <= 2000; ++ms)
        assert(r02_led_step_ms() == waveform[ms]);
    puts("PASS idle status restores the 2000 ms waveform");

    r02_led_status(3);
    for (unsigned tick = 0; tick < 4500; ++tick)
        assert(r02_led_step_ms() == 500);
    r02_led_status(3);
    for (unsigned tick = 0; tick < 6000; ++tick)
        assert(r02_led_step_ms() == 500);
    assert(r02_led_step_ms() == waveform[501]);
    puts("PASS a refreshed waiting status holds 50% and expires after 6000 ms");

    r02_led_status(3);
    assert(r02_led_step_ms() == 500);
    r02_led_status(2);
    const unsigned workingPhase = 502 + workingStep;
    assert(r02_led_step_ms() == waveform[workingPhase]);
    puts("PASS switching from waiting to working immediately resumes fast breathing");

    r02_led_status(2);
    for (unsigned ms = 1; ms <= 6000; ++ms)
        assert(r02_led_step_ms() == waveform[(workingPhase + workingStep * ms) % 2000]);
    assert(r02_led_step_ms() == waveform[workingPhase + 1]);
    puts("PASS working status expires to slow breathing after 6000 ms");

    assert(R02_LED_PWM_HZ == 500);
    r02_led_reader(R02_LED_READER_WARNING);
    for (unsigned ms = 0; ms < 600; ++ms) assert(r02_led_step_ms() == 500);
    r02_led_reader(R02_LED_READER_ACTIVE);
    for (unsigned ms = 0; ms < 500; ++ms) waveform[ms] = r02_led_step_ms();
    for (unsigned ms = 0; ms < 500; ++ms) assert(r02_led_step_ms() == waveform[ms]);
    r02_led_status(2);
    r02_led_reader(R02_LED_READER_IDLE);
    for (unsigned ms = 0; ms < 2000; ++ms) waveform[ms] = r02_led_step_ms();
    for (unsigned ms = 0; ms < 2000; ++ms) assert(r02_led_step_ms() == waveform[ms]);
    r02_led_reader(R02_LED_READER_OFF);
    puts("PASS reader overrides host status with 50% steady, 500 ms active, and 2000 ms idle");
    return 0;
}
