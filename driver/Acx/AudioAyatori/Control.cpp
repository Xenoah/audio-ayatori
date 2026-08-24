#include <wdm.h>
#include <windef.h>

#include "public.h"
#include "cpp_utils.h"
#include "CableDevice.h"
#include "Control.h"

DEFINE_GUID(
    GUID_DEVINTERFACE_AUDIO_AYATORI_CONTROL,
    0x9d733c8c, 0x5a4d, 0x4b3c, 0xaf, 0x1b, 0x4a, 0xf0, 0x78, 0xe9, 0x77, 0x35);

static
BOOLEAN
IsEmptyGuid(
    _In_ const GUID* Value
)
{
    static const GUID empty = {};
    return IsEqualGUID(*Value, empty);
}

static
NTSTATUS
ValidateHeader(
    _In_ const AYATORI_CONTROL_HEADER* Header,
    _In_ ULONG ExpectedSize
)
{
    if (Header->Size != ExpectedSize)
    {
        return STATUS_INFO_LENGTH_MISMATCH;
    }

    if (Header->Version != AYATORI_CONTROL_ABI_VERSION)
    {
        return STATUS_REVISION_MISMATCH;
    }

    return STATUS_SUCCESS;
}

static
NTSTATUS
GetBoundedName(
    _In_reads_(AYATORI_MAX_CABLE_NAME_CHARS) const WCHAR* Buffer,
    _Out_ UNICODE_STRING* Name
)
{
    USHORT characterCount = 0;
    while (characterCount < AYATORI_MAX_CABLE_NAME_CHARS && Buffer[characterCount] != L'\0')
    {
        ++characterCount;
    }

    if (characterCount == 0)
    {
        return STATUS_INVALID_PARAMETER;
    }

    Name->Buffer = const_cast<PWCH>(Buffer);
    Name->Length = characterCount * sizeof(WCHAR);
    Name->MaximumLength = Name->Length;
    return STATUS_SUCCESS;
}

static
PCODEC_DEVICE_CONTEXT
FindCableLocked(
    _In_ PAYATORI_BUS_CONTEXT BusContext,
    _In_ const GUID* CableId
)
{
    for (PLIST_ENTRY entry = BusContext->CableList.Flink;
         entry != &BusContext->CableList;
         entry = entry->Flink)
    {
        PCODEC_DEVICE_CONTEXT cable = CONTAINING_RECORD(entry, CODEC_DEVICE_CONTEXT, ListEntry);
        if (IsEqualGUID(cable->CableId, *CableId))
        {
            return cable;
        }
    }

    return nullptr;
}

static
BOOLEAN
HasComponentCollisionLocked(
    _In_ PAYATORI_BUS_CONTEXT BusContext,
    _In_ const GUID* RenderComponentId,
    _In_ const GUID* CaptureComponentId
)
{
    for (PLIST_ENTRY entry = BusContext->CableList.Flink;
         entry != &BusContext->CableList;
         entry = entry->Flink)
    {
        PCODEC_DEVICE_CONTEXT cable = CONTAINING_RECORD(entry, CODEC_DEVICE_CONTEXT, ListEntry);
        if (IsEqualGUID(*RenderComponentId, cable->RenderComponentId) ||
            IsEqualGUID(*RenderComponentId, cable->CaptureComponentId) ||
            IsEqualGUID(*CaptureComponentId, cable->RenderComponentId) ||
            IsEqualGUID(*CaptureComponentId, cable->CaptureComponentId))
        {
            return TRUE;
        }
    }

    return FALSE;
}

static
NTSTATUS
CreateCable(
    _In_ WDFDEVICE Device,
    _In_ WDFREQUEST Request
)
{
    PAYATORI_CREATE_CABLE_INPUT input = nullptr;
    size_t inputLength = 0;
    RETURN_NTSTATUS_IF_FAILED(WdfRequestRetrieveInputBuffer(
        Request,
        sizeof(AYATORI_CREATE_CABLE_INPUT),
        reinterpret_cast<PVOID*>(&input),
        &inputLength));
    UNREFERENCED_PARAMETER(inputLength);

    RETURN_NTSTATUS_IF_FAILED(ValidateHeader(
        reinterpret_cast<PAYATORI_CONTROL_HEADER>(input),
        sizeof(*input)));
    RETURN_NTSTATUS_IF_TRUE(IsEmptyGuid(&input->CableId), STATUS_INVALID_PARAMETER);

    UNICODE_STRING name = {};
    RETURN_NTSTATUS_IF_FAILED(GetBoundedName(input->Name, &name));

    PAYATORI_BUS_CONTEXT busContext = GetAyatoriBusContext(Device);
    GUID renderComponentId = {};
    GUID captureComponentId = {};
    AyatoriDeriveComponentIds(
        &input->CableId,
        &renderComponentId,
        &captureComponentId);
    RETURN_NTSTATUS_IF_TRUE(
        IsEmptyGuid(&renderComponentId) || IsEmptyGuid(&captureComponentId),
        STATUS_INVALID_PARAMETER);

    WdfWaitLockAcquire(busContext->CableLock, nullptr);

    if (busContext->CableCount >= AYATORI_MAX_CABLES)
    {
        WdfWaitLockRelease(busContext->CableLock);
        return STATUS_TOO_MANY_NAMES;
    }

    if (FindCableLocked(busContext, &input->CableId) != nullptr)
    {
        WdfWaitLockRelease(busContext->CableLock);
        return STATUS_OBJECT_NAME_COLLISION;
    }

    if (HasComponentCollisionLocked(
        busContext,
        &renderComponentId,
        &captureComponentId))
    {
        WdfWaitLockRelease(busContext->CableLock);
        return STATUS_OBJECT_NAME_COLLISION;
    }

    WdfWaitLockRelease(busContext->CableLock);

    // The queue is sequential, so no competing CREATE can pass validation.
    // Do not hold CableLock while ACX/PnP synchronously enumerates the PDO.
    WDFDEVICE cableDevice = nullptr;
    NTSTATUS status = AyatoriCreateCableDevice(
        Device,
        &input->CableId,
        &name,
        &cableDevice);
    if (!NT_SUCCESS(status))
    {
        return status;
    }

    PCODEC_DEVICE_CONTEXT cableContext = GetCodecDeviceContext(cableDevice);
    WdfWaitLockAcquire(busContext->CableLock, nullptr);
    InsertTailList(&busContext->CableList, &cableContext->ListEntry);
    cableContext->Listed = TRUE;
    ++busContext->CableCount;
    WdfWaitLockRelease(busContext->CableLock);
    return STATUS_SUCCESS;
}

static
VOID
CopyCableRecord(
    _Out_ PAYATORI_CABLE_RECORD Record,
    _In_ PCODEC_DEVICE_CONTEXT Cable
)
{
    WdfWaitLockAcquire(Cable->StateLock, nullptr);
    RtlZeroMemory(Record, sizeof(*Record));
    Record->Size = sizeof(*Record);
    Record->Version = AYATORI_CONTROL_ABI_VERSION;
    Record->CableId = Cable->CableId;
    Record->State = static_cast<ULONG>(Cable->State);
    Record->ActiveRenderStreams = static_cast<ULONG>(
        InterlockedCompareExchange(&Cable->ActiveRenderStreams, 0, 0));
    Record->ActiveCaptureStreams = static_cast<ULONG>(
        InterlockedCompareExchange(&Cable->ActiveCaptureStreams, 0, 0));
    RtlCopyMemory(Record->Name, Cable->Name, sizeof(Record->Name));
    WdfWaitLockRelease(Cable->StateLock);
}

static
NTSTATUS
RemoveCable(
    _In_ WDFDEVICE Device,
    _In_ WDFREQUEST Request
)
{
    PAYATORI_REMOVE_CABLE_INPUT input = nullptr;
    RETURN_NTSTATUS_IF_FAILED(WdfRequestRetrieveInputBuffer(
        Request,
        sizeof(*input),
        reinterpret_cast<PVOID*>(&input),
        nullptr));
    RETURN_NTSTATUS_IF_FAILED(ValidateHeader(
        reinterpret_cast<PAYATORI_CONTROL_HEADER>(input),
        sizeof(*input)));
    RETURN_NTSTATUS_IF_TRUE(IsEmptyGuid(&input->CableId), STATUS_INVALID_PARAMETER);

    PAYATORI_BUS_CONTEXT busContext = GetAyatoriBusContext(Device);
    WdfWaitLockAcquire(busContext->CableLock, nullptr);

    PCODEC_DEVICE_CONTEXT cable = FindCableLocked(busContext, &input->CableId);
    if (cable == nullptr)
    {
        WdfWaitLockRelease(busContext->CableLock);
        return STATUS_NOT_FOUND;
    }

    WdfWaitLockAcquire(cable->StateLock, nullptr);
    if (cable->ActiveRenderStreams != 0 || cable->ActiveCaptureStreams != 0)
    {
        WdfWaitLockRelease(cable->StateLock);
        WdfWaitLockRelease(busContext->CableLock);
        return STATUS_DEVICE_BUSY;
    }

    AYATORI_CABLE_STATE previousState = cable->State;
    cable->State = AyatoriCableStateRemoving;
    WDFDEVICE cableDevice = cable->Device;
    WdfObjectReference(cableDevice);
    RemoveEntryList(&cable->ListEntry);
    InitializeListHead(&cable->ListEntry);
    cable->Listed = FALSE;
    ASSERT(busContext->CableCount > 0);
    --busContext->CableCount;
    WdfWaitLockRelease(cable->StateLock);
    WdfWaitLockRelease(busContext->CableLock);

    // ACX serializes PnP removal and deletes the child asynchronously. Do not
    // hold the registry lock across PnP, and keep a WDF reference until this
    // handler no longer needs the child handle.
    NTSTATUS status = AcxDeviceRemoveCircuitDevice(Device, cableDevice);
    if (!NT_SUCCESS(status))
    {
        WdfWaitLockAcquire(busContext->CableLock, nullptr);
        WdfWaitLockAcquire(cable->StateLock, nullptr);
        cable->State = previousState;
        InsertTailList(&busContext->CableList, &cable->ListEntry);
        cable->Listed = TRUE;
        ++busContext->CableCount;
        WdfWaitLockRelease(cable->StateLock);
        WdfWaitLockRelease(busContext->CableLock);
    }

    WdfObjectDereference(cableDevice);
    return status;
}

static
NTSTATUS
ListCables(
    _In_ WDFDEVICE Device,
    _In_ WDFREQUEST Request,
    _Out_ size_t* Information
)
{
    PAYATORI_CONTROL_HEADER input = nullptr;
    RETURN_NTSTATUS_IF_FAILED(WdfRequestRetrieveInputBuffer(
        Request,
        sizeof(*input),
        reinterpret_cast<PVOID*>(&input),
        nullptr));
    RETURN_NTSTATUS_IF_FAILED(ValidateHeader(input, sizeof(*input)));

    PAYATORI_BUS_CONTEXT busContext = GetAyatoriBusContext(Device);
    WdfWaitLockAcquire(busContext->CableLock, nullptr);

    ULONG requiredSize = FIELD_OFFSET(AYATORI_LIST_CABLES_OUTPUT, Cables) +
        busContext->CableCount * sizeof(AYATORI_CABLE_RECORD);
    PAYATORI_LIST_CABLES_OUTPUT output = nullptr;
    size_t outputLength = 0;
    NTSTATUS status = WdfRequestRetrieveOutputBuffer(
        Request,
        FIELD_OFFSET(AYATORI_LIST_CABLES_OUTPUT, Cables),
        reinterpret_cast<PVOID*>(&output),
        &outputLength);
    if (!NT_SUCCESS(status))
    {
        WdfWaitLockRelease(busContext->CableLock);
        return status;
    }

    RtlZeroMemory(output, min(outputLength, static_cast<size_t>(requiredSize)));
    output->Size = FIELD_OFFSET(AYATORI_LIST_CABLES_OUTPUT, Cables);
    output->Version = AYATORI_CONTROL_ABI_VERSION;
    output->Count = busContext->CableCount;
    output->RequiredSize = requiredSize;

    if (outputLength < requiredSize)
    {
        *Information = FIELD_OFFSET(AYATORI_LIST_CABLES_OUTPUT, Cables);
        WdfWaitLockRelease(busContext->CableLock);
        return STATUS_BUFFER_OVERFLOW;
    }

    ULONG index = 0;
    for (PLIST_ENTRY entry = busContext->CableList.Flink;
         entry != &busContext->CableList;
         entry = entry->Flink)
    {
        PCODEC_DEVICE_CONTEXT cable = CONTAINING_RECORD(entry, CODEC_DEVICE_CONTEXT, ListEntry);
        CopyCableRecord(&output->Cables[index++], cable);
    }

    *Information = requiredSize;
    WdfWaitLockRelease(busContext->CableLock);
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
VOID
AyatoriEvtIoDeviceControl(
    WDFQUEUE Queue,
    WDFREQUEST Request,
    size_t OutputBufferLength,
    size_t InputBufferLength,
    ULONG IoControlCode
)
{
    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    size_t information = 0;
    NTSTATUS status;

    switch (IoControlCode)
    {
    case IOCTL_AYATORI_CREATE_CABLE:
        status = CreateCable(device, Request);
        break;

    case IOCTL_AYATORI_LIST_CABLES:
        status = ListCables(device, Request, &information);
        break;

    case IOCTL_AYATORI_REMOVE_CABLE:
        status = RemoveCable(device, Request);
        break;

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        break;
    }

    WdfRequestCompleteWithInformation(Request, status, information);
}

_Use_decl_annotations_
PAGED_CODE_SEG
NTSTATUS
AyatoriConfigureControlDevice(
    WDFDEVICE Device
)
{
    PAGED_CODE();

    RETURN_NTSTATUS_IF_FAILED(WdfDeviceCreateDeviceInterface(
        Device,
        &GUID_DEVINTERFACE_AUDIO_AYATORI_CONTROL,
        nullptr));

    WDF_IO_QUEUE_CONFIG queueConfig;
    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = AyatoriEvtIoDeviceControl;

    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ExecutionLevel = WdfExecutionLevelPassive;
    return WdfIoQueueCreate(Device, &queueConfig, &attributes, WDF_NO_HANDLE);
}
