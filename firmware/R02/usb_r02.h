#ifndef R02_USB_DEVICE_H
#define R02_USB_DEVICE_H

#include <stdbool.h>

bool r02_usb_cdc_connected(void);
void r02_usb_stop(void);
void r02_usb_start_msc(void);

#endif
