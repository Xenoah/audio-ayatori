/*++

Copyright (c) Microsoft Corporation.  All rights reserved.

    THIS CODE AND INFORMATION IS PROVIDED "AS IS" WITHOUT WARRANTY OF ANY
    KIND, EITHER EXPRESSED OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
    IMPLIED WARRANTIES OF MERCHANTABILITY AND/OR FITNESS FOR A PARTICULAR
    PURPOSE.

Module Name:

    DriverSettings.h

Abstract:

    Contains guid definitions and other definitions used by the render and capture circuits
    for this specific driver. Driver developers should replace these definitions with their
    own. 

Environment:

    Kernel mode

--*/

// Defining the component ID for the capture circuit. This ID uniquely identifies the circuit instance (vendor specific):
DEFINE_GUID(CODEC_CAPTURE_COMPONENT_GUID, 0x6c6e14bf, 0x9dcc, 0x47dd, 0x93, 0xe8, 0x96, 0xd0, 0x3a, 0x9d, 0xc4, 0xa2);

// Defines a custom name for the capture circuit bridge pin:
DEFINE_GUID(MIC_CUSTOM_NAME, 0xc1d19075, 0x89f2, 0x4197, 0xb5, 0x28, 0x63, 0xd7, 0x73, 0x25, 0x80, 0xaf);

// Defining the component ID for the render circuit. This ID uniquely identifies the circuit instance (vendor specific):
DEFINE_GUID(CODEC_RENDER_COMPONENT_GUID, 0x8a971368, 0x1263, 0x42bd, 0x92, 0xc0, 0xed, 0x15, 0xb9, 0x76, 0xc9, 0xa1);

// Stable identity of the initial cable enumerated before the control plane exists.
DEFINE_GUID(AYATORI_DEFAULT_CABLE_ID, 0x5e1dfb1e, 0x69db, 0x4aa0, 0xb8, 0x1e, 0xce, 0xc3, 0x74, 0xeb, 0xe2, 0x66);

// This is always the definition for the system container guid:
DEFINE_GUID(SYSTEM_CONTAINER_GUID, 0x00000000, 0x0000, 0x0000, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);

// Driver developers should update this guid if the container is a device rather than a
// system. Otherwise, this GUID should stay the same:
DEFINE_GUID(DEVICE_CONTAINER_GUID, 0x00000000, 0x0000, 0x0000, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);

// AudioCodec driver tag:
#define DRIVER_TAG (ULONG) 'yAAa'

// The idle timeout in msec for power policy structure:
#define IDLE_TIMEOUT_MSEC (ULONG) 10000

// The WPP control GUID defined in Trace.h should also be updated to be unique.

// These strings must match the interface reference names in AudioAyatori.inf.
DECLARE_CONST_UNICODE_STRING(captureCircuitName, L"AyatoriCapture0");

DECLARE_CONST_UNICODE_STRING(renderCircuitName, L"AyatoriRender0");
