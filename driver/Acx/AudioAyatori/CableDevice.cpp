#include <wdm.h>
#include <windef.h>
#include <ks.h>
#include <ksmedia.h>

#include "public.h"
#include "cpp_utils.h"
#include "AudioRingBuffer.h"
#include "DriverSettings.h"
#include "CableDevice.h"

DECLARE_CONST_UNICODE_STRING(AyatoriCableHardwareId, L"AudioAyatori\\Cable");
DECLARE_CONST_UNICODE_STRING(AyatoriCableDescription, L"Audio Ayatori virtual cable");
DECLARE_CONST_UNICODE_STRING(AyatoriCableLocation, L"Audio Ayatori virtual audio bus");

PAGED_CODE_SEG
NTSTATUS
AyatoriCreateCableDevice(
    _In_ WDFDEVICE ParentDevice,
    _In_ const GUID* CableId,
    _In_ const UNICODE_STRING* DisplayName,
    _Out_ WDFDEVICE* CableDevice
)
{
    PAGED_CODE();

    PWDFDEVICE_INIT deviceInit = nullptr;
    WDFDEVICE device = nullptr;
    UNICODE_STRING cableIdString = {};
    WCHAR deviceIdBuffer[160] = {};
    WCHAR instanceIdBuffer[80] = {};
    UNICODE_STRING deviceId = {};
    UNICODE_STRING instanceId = {};

    RETURN_NTSTATUS_IF_TRUE(
        ParentDevice == nullptr || CableId == nullptr || DisplayName == nullptr || CableDevice == nullptr,
        STATUS_INVALID_PARAMETER);

    *CableDevice = nullptr;

    RETURN_NTSTATUS_IF_FAILED(RtlStringFromGUID(*CableId, &cableIdString));
    auto freeCableId = scope_exit([&cableIdString]() {
        RtlFreeUnicodeString(&cableIdString);
    });

    RtlInitEmptyUnicodeString(&deviceId, deviceIdBuffer, sizeof(deviceIdBuffer));
    RETURN_NTSTATUS_IF_FAILED(RtlUnicodeStringPrintf(
        &deviceId,
        L"AudioAyatori\\Cable_%wZ",
        &cableIdString));

    RtlInitEmptyUnicodeString(&instanceId, instanceIdBuffer, sizeof(instanceIdBuffer));
    RETURN_NTSTATUS_IF_FAILED(RtlUnicodeStringPrintf(
        &instanceId,
        L"%wZ",
        &cableIdString));

    deviceInit = WdfPdoInitAllocate(ParentDevice);
    RETURN_NTSTATUS_IF_TRUE(deviceInit == nullptr, STATUS_INSUFFICIENT_RESOURCES);
    auto freeDeviceInit = scope_exit([&deviceInit]() {
        if (deviceInit != nullptr)
        {
            WdfDeviceInitFree(deviceInit);
        }
    });

    RETURN_NTSTATUS_IF_FAILED(WdfPdoInitAssignDeviceID(deviceInit, &deviceId));
    RETURN_NTSTATUS_IF_FAILED(WdfPdoInitAddHardwareID(deviceInit, &deviceId));
    RETURN_NTSTATUS_IF_FAILED(WdfPdoInitAddHardwareID(deviceInit, &AyatoriCableHardwareId));
    RETURN_NTSTATUS_IF_FAILED(WdfPdoInitAssignInstanceID(deviceInit, &instanceId));
    RETURN_NTSTATUS_IF_FAILED(WdfPdoInitAddDeviceText(
        deviceInit,
        &AyatoriCableDescription,
        &AyatoriCableLocation,
        0x0411));
    WdfPdoInitSetDefaultLocale(deviceInit, 0x0411);

    ACX_DEVICEINIT_CONFIG acxDeviceInitConfig;
    ACX_DEVICEINIT_CONFIG_INIT(&acxDeviceInitConfig);
    acxDeviceInitConfig.Flags |= AcxDeviceInitConfigRawDevice;
    RETURN_NTSTATUS_IF_FAILED(AcxDeviceInitInitialize(deviceInit, &acxDeviceInitConfig));

    WDF_PNPPOWER_EVENT_CALLBACKS pnpCallbacks;
    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnpCallbacks);
    pnpCallbacks.EvtDevicePrepareHardware = Codec_EvtDevicePrepareHardware;
    pnpCallbacks.EvtDeviceReleaseHardware = Codec_EvtDeviceReleaseHardware;
    WdfDeviceInitSetPnpPowerEventCallbacks(deviceInit, &pnpCallbacks);

    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, CODEC_DEVICE_CONTEXT);
    attributes.EvtCleanupCallback = Codec_EvtDeviceContextCleanup;
    attributes.ExecutionLevel = WdfExecutionLevelPassive;
    RETURN_NTSTATUS_IF_FAILED(WdfDeviceCreate(&deviceInit, &attributes, &device));
    freeDeviceInit.release();

    auto deleteDeviceOnFailure = scope_exit([&device]() {
        if (device != nullptr)
        {
            WdfObjectDelete(device);
        }
    });

    PCODEC_DEVICE_CONTEXT context = GetCodecDeviceContext(device);
    RETURN_NTSTATUS_IF_TRUE(context == nullptr, STATUS_INTERNAL_ERROR);
    RtlZeroMemory(context, sizeof(*context));
    context->ParentDevice = ParentDevice;
    context->CableId = *CableId;
    context->State = AyatoriCableStateInitializing;
    RETURN_NTSTATUS_IF_TRUE(
        DisplayName->Buffer == nullptr ||
        DisplayName->Length == 0 ||
        DisplayName->Length > (ARRAYSIZE(context->Name) - 1) * sizeof(WCHAR),
        STATUS_NAME_TOO_LONG);
    RETURN_NTSTATUS_IF_FAILED(RtlStringCchCopyNW(
        context->Name,
        ARRAYSIZE(context->Name),
        DisplayName->Buffer,
        DisplayName->Length / sizeof(WCHAR)));

    context->Ring = static_cast<PAYATORI_AUDIO_RING>(
        ExAllocatePool2(POOL_FLAG_NON_PAGED, sizeof(AYATORI_AUDIO_RING), DRIVER_TAG));
    RETURN_NTSTATUS_IF_TRUE(context->Ring == nullptr, STATUS_INSUFFICIENT_RESOURCES);
    RETURN_NTSTATUS_IF_FAILED(AyatoriRingInitialize(context->Ring, AYATORI_RING_CAPACITY_BYTES));

    ACX_DEVICE_CONFIG acxDeviceConfig;
    ACX_DEVICE_CONFIG_INIT(&acxDeviceConfig);
    RETURN_NTSTATUS_IF_FAILED(AcxDeviceInitialize(device, &acxDeviceConfig));

    WDF_DEVICE_PNP_CAPABILITIES pnpCapabilities;
    WDF_DEVICE_PNP_CAPABILITIES_INIT(&pnpCapabilities);
    pnpCapabilities.SurpriseRemovalOK = WdfTrue;
    pnpCapabilities.UniqueID = WdfTrue;
    WdfDeviceSetPnpCapabilities(device, &pnpCapabilities);

    RETURN_NTSTATUS_IF_FAILED(CodecR_AddStaticRender(
        device,
        &CODEC_RENDER_COMPONENT_GUID,
        &renderCircuitName));
    RETURN_NTSTATUS_IF_FAILED(CodecC_AddStaticCapture(
        device,
        &CODEC_CAPTURE_COMPONENT_GUID,
        &MIC_CUSTOM_NAME,
        &captureCircuitName));

    RETURN_NTSTATUS_IF_FAILED(AcxDeviceAddCircuitDevice(ParentDevice, device));
    context->State = AyatoriCableStateReady;
    *CableDevice = device;
    deleteDeviceOnFailure.release();
    return STATUS_SUCCESS;
}
