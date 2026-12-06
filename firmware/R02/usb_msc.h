#ifndef R02_USB_MSC_H
#define R02_USB_MSC_H

#include <stdbool.h>
#include <stdint.h>

enum { R02_MSC_IN = 0x81, R02_MSC_OUT = 0x01, R02_MSC_PACKET = 64 };

/* The USB class reports these events from interrupt context. */
void r02_msc_configured(bool configured);
void r02_msc_reset(void);
void r02_msc_clear_halt(uint8_t endpoint);
void r02_msc_out_done(uint16_t received);
void r02_msc_in_done(void);

void r02_msc_begin(void);
void r02_msc_poll(void (*idle)(void));
bool r02_msc_busy(void);
bool r02_msc_hold_if_idle(void);
void r02_msc_release(void);
void r02_msc_request_stop(void);
bool r02_msc_can_stop(void);

/* Transport adapter. Only the short endpoint operations run under this lock. */
uint32_t r02_msc_usb_lock(void);
void r02_msc_usb_unlock(uint32_t saved);
bool r02_msc_usb_receive(uint8_t *data, uint16_t size);
bool r02_msc_usb_send(uint8_t *data, uint16_t size);
bool r02_msc_usb_pause_out(void);
void r02_msc_usb_stall(uint8_t endpoint);

#endif
