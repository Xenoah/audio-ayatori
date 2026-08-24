#pragma once

#include <ntddk.h>

#define AYATORI_RING_CAPACITY_BYTES (4096u * 8u)

typedef struct _AYATORI_AUDIO_RING
{
    KSPIN_LOCK Lock;
    PUCHAR Buffer;
    ULONG Capacity;
    ULONG ReadOffset;
    ULONG WriteOffset;
    ULONG Used;
    volatile LONG64 BytesWritten;
    volatile LONG64 BytesRead;
    volatile LONG64 UnderrunBytes;
    volatile LONG64 OverrunBytes;
} AYATORI_AUDIO_RING, *PAYATORI_AUDIO_RING;

_Must_inspect_result_
NTSTATUS
AyatoriRingInitialize(
    _Out_ PAYATORI_AUDIO_RING Ring,
    _In_ ULONG Capacity
);

VOID
AyatoriRingCleanup(
    _Inout_ PAYATORI_AUDIO_RING Ring
);

VOID
AyatoriRingReset(
    _Inout_ PAYATORI_AUDIO_RING Ring
);

_IRQL_requires_max_(DISPATCH_LEVEL)
ULONG
AyatoriRingWrite(
    _Inout_ PAYATORI_AUDIO_RING Ring,
    _In_reads_bytes_(ByteCount) const VOID* Source,
    _In_ ULONG ByteCount
);

_IRQL_requires_max_(DISPATCH_LEVEL)
ULONG
AyatoriRingRead(
    _Inout_ PAYATORI_AUDIO_RING Ring,
    _Out_writes_bytes_all_(ByteCount) VOID* Destination,
    _In_ ULONG ByteCount
);
