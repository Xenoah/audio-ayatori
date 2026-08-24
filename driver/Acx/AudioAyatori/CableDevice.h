#pragma once

#include "public.h"

EVT_WDF_DEVICE_PREPARE_HARDWARE AyatoriCableEvtPrepareHardware;
EVT_WDF_DEVICE_RELEASE_HARDWARE AyatoriCableEvtReleaseHardware;

PAGED_CODE_SEG
NTSTATUS
AyatoriCreateCableDevice(
    _In_ WDFDEVICE ParentDevice,
    _In_ const GUID* CableId,
    _In_ const UNICODE_STRING* DisplayName,
    _Out_ WDFDEVICE* CableDevice
);
