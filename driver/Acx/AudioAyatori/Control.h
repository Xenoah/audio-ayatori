#pragma once

#include "public.h"

EXTERN_C const GUID GUID_DEVINTERFACE_AUDIO_AYATORI_CONTROL;

EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL AyatoriEvtIoDeviceControl;

PAGED_CODE_SEG
NTSTATUS
AyatoriConfigureControlDevice(
    _In_ WDFDEVICE Device
);
