#include "usb_r02.h"
#include "usb_device.h"
#include "usb_msc.h"
#include "usbd_core.h"
#include "usbd_ctlreq.h"
#include "usbd_ioreq.h"
#include <string.h>

extern USBD_HandleTypeDef hUsbDeviceFS;
extern void Error_Handler(void);
extern uint8_t *USBD_CDC_LangIDStrDescriptor(USBD_SpeedTypeDef speed, uint16_t *length);
extern uint8_t *USBD_CDC_ManufacturerStrDescriptor(USBD_SpeedTypeDef speed, uint16_t *length);
extern uint8_t *USBD_CDC_SerialStrDescriptor(USBD_SpeedTypeDef speed, uint16_t *length);

static uint8_t *device_descriptor(USBD_SpeedTypeDef speed, uint16_t *length)
{
    static uint8_t descriptor[] = {
        18, USB_DESC_TYPE_DEVICE, 0, 2, 0, 0, 0, USB_MAX_EP0_SIZE,
        0x83, 0x04, 0x20, 0x57, 0x09, 0x00,
        USBD_IDX_MFC_STR, USBD_IDX_PRODUCT_STR, USBD_IDX_SERIAL_STR, 1
    };
    (void)speed;
    *length = sizeof(descriptor);
    return descriptor;
}

static uint8_t *product_descriptor(USBD_SpeedTypeDef speed, uint16_t *length)
{
    static uint8_t desc[48];
    (void)speed;
    USBD_GetString((uint8_t *)"CodeX Tools TF Reader", desc, length);
    return desc;
}

static uint8_t *config_descriptor(uint16_t *length)
{
    static uint8_t descriptor[] = {
        9, USB_DESC_TYPE_CONFIGURATION, 32, 0, 1, 1, 0, 0x80, 250,
        9, USB_DESC_TYPE_INTERFACE, 0, 0, 2, 0x08, 0x06, 0x50, 0,
        7, USB_DESC_TYPE_ENDPOINT, R02_MSC_IN, USBD_EP_TYPE_BULK, R02_MSC_PACKET, 0, 0,
        7, USB_DESC_TYPE_ENDPOINT, R02_MSC_OUT, USBD_EP_TYPE_BULK, R02_MSC_PACKET, 0, 0
    };
    *length = sizeof(descriptor);
    return descriptor;
}

static uint8_t *no_descriptor(uint16_t *length)
{
    *length = 0;
    return NULL;
}

static USBD_DescriptorsTypeDef descriptors = {
    .GetDeviceDescriptor = device_descriptor,
    .GetLangIDStrDescriptor = USBD_CDC_LangIDStrDescriptor,
    .GetManufacturerStrDescriptor = USBD_CDC_ManufacturerStrDescriptor,
    .GetProductStrDescriptor = product_descriptor,
    .GetSerialStrDescriptor = USBD_CDC_SerialStrDescriptor
};

static uint8_t msc_init(USBD_HandleTypeDef *dev, uint8_t config)
{
    (void)config;
    if (USBD_LL_OpenEP(dev, R02_MSC_IN, USBD_EP_TYPE_BULK, R02_MSC_PACKET) != USBD_OK)
        return USBD_FAIL;
    if (USBD_LL_OpenEP(dev, R02_MSC_OUT, USBD_EP_TYPE_BULK, R02_MSC_PACKET) != USBD_OK) {
        USBD_LL_CloseEP(dev, R02_MSC_IN);
        return USBD_FAIL;
    }
    dev->ep_in[R02_MSC_IN & 0x0f].is_used = 1;
    dev->ep_out[R02_MSC_OUT].is_used = 1;
    dev->pClassData = dev; /* The Cube stack checks this on USB bus reset. */
    r02_msc_configured(true);
    return USBD_OK;
}

static uint8_t msc_deinit(USBD_HandleTypeDef *dev, uint8_t config)
{
    (void)config;
    if (dev->pClassData) {
        USBD_LL_CloseEP(dev, R02_MSC_IN);
        USBD_LL_CloseEP(dev, R02_MSC_OUT);
        dev->ep_in[R02_MSC_IN & 0x0f].is_used = 0;
        dev->ep_out[R02_MSC_OUT].is_used = 0;
        dev->pClassData = NULL;
    }
    r02_msc_configured(false);
    return USBD_OK;
}

static void cancel_endpoints(USBD_HandleTypeDef *dev)
{
    PCD_HandleTypeDef *pcd = dev->pData;
    /* The BOT reset preserves halt and data-toggle state. Stop a pending transfer
     * before exposing its buffer to another command. */
    if (!USBD_LL_IsStallEP(dev, R02_MSC_OUT)) HAL_PCD_EP_Abort(pcd, R02_MSC_OUT);
    if (!USBD_LL_IsStallEP(dev, R02_MSC_IN)) HAL_PCD_EP_Abort(pcd, R02_MSC_IN);
    PCD_CLEAR_RX_EP_CTR(pcd->Instance, R02_MSC_OUT);
    PCD_CLEAR_TX_EP_CTR(pcd->Instance, R02_MSC_IN & 0xf);
}

static uint8_t msc_setup(USBD_HandleTypeDef *dev, USBD_SetupReqTypedef *req)
{
    static uint8_t zero[2] = {0};
    if (dev->dev_state == USBD_STATE_CONFIGURED && req->wValue == 0) {
        if (req->wIndex == 0) {
            if (req->bmRequest == 0xa1 && req->bRequest == 0xfe && req->wLength == 1)
                return USBD_CtlSendData(dev, zero, 1); /* GET_MAX_LUN */
            if (req->bmRequest == 0x21 && req->bRequest == 0xff && req->wLength == 0) {
                cancel_endpoints(dev);
                r02_msc_reset();
                return USBD_OK; /* Cube acknowledges zero-length interface requests. */
            }
            if (req->bmRequest == 0x81 && req->bRequest == USB_REQ_GET_INTERFACE && req->wLength == 1)
                return USBD_CtlSendData(dev, zero, 1);
            if (req->bmRequest == 0x81 && req->bRequest == USB_REQ_GET_STATUS && req->wLength == 2)
                return USBD_CtlSendData(dev, zero, 2);
            if (req->bmRequest == 0x01 && req->bRequest == USB_REQ_SET_INTERFACE && req->wLength == 0)
                return USBD_OK;
        }
        if (req->bmRequest == 0x02 && req->bRequest == USB_REQ_CLEAR_FEATURE && req->wLength == 0 &&
            (req->wIndex == R02_MSC_IN || req->wIndex == R02_MSC_OUT)) {
            /* Cube clears the halt before notifying the class. On G4 this sets
             * OUT VALID, but BOT may still be waiting for the other endpoint. */
            if (req->wIndex == R02_MSC_OUT) HAL_PCD_EP_Abort(dev->pData, R02_MSC_OUT);
            r02_msc_clear_halt((uint8_t)req->wIndex);
            return USBD_OK;
        }
    }
    USBD_CtlError(dev, req);
    return USBD_FAIL;
}

static uint8_t msc_out(USBD_HandleTypeDef *dev, uint8_t ep)
{
    if (ep == R02_MSC_OUT) r02_msc_out_done((uint16_t)USBD_LL_GetRxDataSize(dev, ep));
    return USBD_OK;
}

static uint8_t msc_in(USBD_HandleTypeDef *dev, uint8_t ep)
{
    (void)dev;
    if (ep == (R02_MSC_IN & 0xf)) r02_msc_in_done();
    return USBD_OK;
}

static USBD_ClassTypeDef msc_class = {
    .Init = msc_init, .DeInit = msc_deinit, .Setup = msc_setup,
    .DataIn = msc_in, .DataOut = msc_out, .GetFSConfigDescriptor = config_descriptor,
    .GetHSConfigDescriptor = no_descriptor, .GetOtherSpeedConfigDescriptor = no_descriptor,
    .GetDeviceQualifierDescriptor = no_descriptor
};

uint32_t r02_msc_usb_lock(void)
{
    uint32_t saved = __get_PRIMASK();
    __disable_irq();
    return saved;
}

void r02_msc_usb_unlock(uint32_t saved) { __set_PRIMASK(saved); }

bool r02_msc_usb_receive(uint8_t *data, uint16_t size)
{
    return USBD_LL_PrepareReceive(&hUsbDeviceFS, R02_MSC_OUT, data, size) == USBD_OK;
}

bool r02_msc_usb_send(uint8_t *data, uint16_t size)
{
    return USBD_LL_Transmit(&hUsbDeviceFS, R02_MSC_IN, data, size) == USBD_OK;
}

bool r02_msc_usb_pause_out(void)
{
    PCD_HandleTypeDef *pcd = hUsbDeviceFS.pData;
    HAL_PCD_EP_Abort(pcd, R02_MSC_OUT);
    return (PCD_GET_ENDPOINT(pcd->Instance, R02_MSC_OUT) & USB_EP_CTR_RX) != 0;
}

void r02_msc_usb_stall(uint8_t endpoint) { USBD_LL_StallEP(&hUsbDeviceFS, endpoint); }

bool r02_usb_cdc_connected(void) { return hUsbDeviceFS.dev_state == USBD_STATE_CONFIGURED; }

void r02_usb_stop(void)
{
    HAL_NVIC_DisableIRQ(USB_LP_IRQn);
    USBD_Stop(&hUsbDeviceFS);
    USBD_LL_DeInit(&hUsbDeviceFS);
    HAL_NVIC_ClearPendingIRQ(USB_LP_IRQn);
    memset(&hUsbDeviceFS, 0, sizeof(hUsbDeviceFS));
}

void r02_usb_start_msc(void)
{
    if (USBD_Init(&hUsbDeviceFS, &descriptors, DEVICE_FS) != USBD_OK ||
        USBD_RegisterClass(&hUsbDeviceFS, &msc_class) != USBD_OK ||
        USBD_Start(&hUsbDeviceFS) != USBD_OK)
        Error_Handler();
}
