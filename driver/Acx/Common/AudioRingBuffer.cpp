#include "AudioRingBuffer.h"

#define AYATORI_RING_TAG (ULONG)'rAAa'

_Use_decl_annotations_
NTSTATUS
AyatoriRingInitialize(
    PAYATORI_AUDIO_RING Ring,
    ULONG Capacity
)
{
    if (Ring == nullptr || Capacity == 0)
    {
        return STATUS_INVALID_PARAMETER;
    }

    RtlZeroMemory(Ring, sizeof(*Ring));
    Ring->Buffer = static_cast<PUCHAR>(
        ExAllocatePool2(POOL_FLAG_NON_PAGED, Capacity, AYATORI_RING_TAG));
    if (Ring->Buffer == nullptr)
    {
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    Ring->Capacity = Capacity;
    KeInitializeSpinLock(&Ring->Lock);
    RtlZeroMemory(Ring->Buffer, Ring->Capacity);
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
VOID
AyatoriRingCleanup(
    PAYATORI_AUDIO_RING Ring
)
{
    if (Ring == nullptr)
    {
        return;
    }

    if (Ring->Buffer != nullptr)
    {
        ExFreePoolWithTag(Ring->Buffer, AYATORI_RING_TAG);
    }

    RtlZeroMemory(Ring, sizeof(*Ring));
}

_Use_decl_annotations_
VOID
AyatoriRingReset(
    PAYATORI_AUDIO_RING Ring
)
{
    KIRQL oldIrql;

    if (Ring == nullptr || Ring->Buffer == nullptr)
    {
        return;
    }

    KeAcquireSpinLock(&Ring->Lock, &oldIrql);
    Ring->ReadOffset = 0;
    Ring->WriteOffset = 0;
    Ring->Used = 0;
    RtlZeroMemory(Ring->Buffer, Ring->Capacity);
    KeReleaseSpinLock(&Ring->Lock, oldIrql);
}

static
VOID
CopyIntoRing(
    _Inout_ PAYATORI_AUDIO_RING Ring,
    _In_reads_bytes_(ByteCount) const UCHAR* Source,
    _In_ ULONG ByteCount
)
{
    ULONG first = min(ByteCount, Ring->Capacity - Ring->WriteOffset);
    RtlCopyMemory(Ring->Buffer + Ring->WriteOffset, Source, first);
    RtlCopyMemory(Ring->Buffer, Source + first, ByteCount - first);
    Ring->WriteOffset = (Ring->WriteOffset + ByteCount) % Ring->Capacity;
}

static
VOID
CopyFromRing(
    _Inout_ PAYATORI_AUDIO_RING Ring,
    _Out_writes_bytes_(ByteCount) UCHAR* Destination,
    _In_ ULONG ByteCount
)
{
    ULONG first = min(ByteCount, Ring->Capacity - Ring->ReadOffset);
    RtlCopyMemory(Destination, Ring->Buffer + Ring->ReadOffset, first);
    RtlCopyMemory(Destination + first, Ring->Buffer, ByteCount - first);
    Ring->ReadOffset = (Ring->ReadOffset + ByteCount) % Ring->Capacity;
}

_Use_decl_annotations_
ULONG
AyatoriRingWrite(
    PAYATORI_AUDIO_RING Ring,
    const VOID* Source,
    ULONG ByteCount
)
{
    KIRQL oldIrql;
    ULONG discarded = 0;
    const UCHAR* source = static_cast<const UCHAR*>(Source);

    if (Ring == nullptr || Ring->Buffer == nullptr || Source == nullptr || ByteCount == 0)
    {
        return 0;
    }

    KeAcquireSpinLock(&Ring->Lock, &oldIrql);

    if (ByteCount > Ring->Capacity)
    {
        discarded += ByteCount - Ring->Capacity;
        source += ByteCount - Ring->Capacity;
        ByteCount = Ring->Capacity;
    }

    if (Ring->Used + ByteCount > Ring->Capacity)
    {
        ULONG drop = Ring->Used + ByteCount - Ring->Capacity;
        Ring->ReadOffset = (Ring->ReadOffset + drop) % Ring->Capacity;
        Ring->Used -= drop;
        discarded += drop;
    }

    CopyIntoRing(Ring, source, ByteCount);
    Ring->Used += ByteCount;
    InterlockedAdd64(&Ring->BytesWritten, ByteCount);
    if (discarded != 0)
    {
        InterlockedAdd64(&Ring->OverrunBytes, discarded);
    }

    KeReleaseSpinLock(&Ring->Lock, oldIrql);
    return ByteCount;
}

_Use_decl_annotations_
ULONG
AyatoriRingRead(
    PAYATORI_AUDIO_RING Ring,
    VOID* Destination,
    ULONG ByteCount
)
{
    KIRQL oldIrql;
    ULONG available;
    UCHAR* destination = static_cast<UCHAR*>(Destination);

    if (Ring == nullptr || Ring->Buffer == nullptr || Destination == nullptr || ByteCount == 0)
    {
        return 0;
    }

    KeAcquireSpinLock(&Ring->Lock, &oldIrql);
    available = min(ByteCount, Ring->Used);
    CopyFromRing(Ring, destination, available);
    Ring->Used -= available;

    if (available < ByteCount)
    {
        ULONG missing = ByteCount - available;
        RtlZeroMemory(destination + available, missing);
        InterlockedAdd64(&Ring->UnderrunBytes, missing);
    }

    InterlockedAdd64(&Ring->BytesRead, available);
    KeReleaseSpinLock(&Ring->Lock, oldIrql);
    return available;
}
