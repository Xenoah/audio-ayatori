using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AudioAyatori.DriverClient;

public sealed class WindowsVirtualCableDriverClient : IVirtualCableDriverClient
{
    public Task<VirtualCableInfo> CreateCableAsync(
        VirtualCableDefinition cable,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(cable);
        if (cable.SampleRate != 48_000 || cable.Channels != 2)
        {
            throw new NotSupportedException("The first driver ABI supports only 48 kHz stereo cables.");
        }

        var input = DriverIoctl.BuildCreateInput(cable);
        using var handle = OpenControlDevice();
        Invoke(handle, DriverIoctl.CreateCable, input, null);

        // PDO/Circuit publication is asynchronous. LIST normally contains the
        // new child immediately, but an Initializing result is valid until PnP
        // finishes publishing both audio endpoints.
        VirtualCableInfo? created = null;
        try
        {
            created = ListCablesCore(handle)
                .FirstOrDefault(item => item.PortId == cable.PortId);
        }
        catch (Win32Exception)
        {
            // CREATE already transferred ownership to the driver. Returning the
            // known descriptor lets the service persist it even if the
            // advisory LIST fails while PnP is still settling.
        }
        catch (InvalidDataException)
        {
            // Same ownership rule as above: a malformed advisory LIST must not
            // turn a successful CREATE into an unmanaged cable.
        }

        return Task.FromResult(created ?? new VirtualCableInfo(
            cable.PortId,
            cable.Name,
            cable.SampleRate,
            cable.Channels,
            VirtualCableState.Initializing,
            0,
            0));
    }

    public Task<IReadOnlyList<VirtualCableInfo>> ListCablesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var handle = OpenControlDevice();
        return Task.FromResult(ListCablesCore(handle));
    }

    public Task RemoveCableAsync(Guid portId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var input = DriverIoctl.BuildRemoveInput(portId);
        using var handle = OpenControlDevice();
        Invoke(handle, DriverIoctl.RemoveCable, input, null);
        return Task.CompletedTask;
    }

    private static IReadOnlyList<VirtualCableInfo> ListCablesCore(SafeFileHandle handle)
    {
        var input = DriverIoctl.BuildListInput();
        var output = new byte[DriverIoctl.MaximumListOutputSize];
        var bytesReturned = Invoke(handle, DriverIoctl.ListCables, input, output);
        return DriverIoctl.ParseListOutput(output, checked((int)bytesReturned));
    }

    private static SafeFileHandle OpenControlDevice()
    {
        var path = FindFirstDeviceInterface(DriverIoctl.DeviceInterfaceId);
        var handle = NativeMethods.CreateFile(
            path,
            NativeMethods.GenericRead | NativeMethods.GenericWrite,
            NativeMethods.FileShareRead | NativeMethods.FileShareWrite,
            IntPtr.Zero,
            NativeMethods.OpenExisting,
            NativeMethods.FileAttributeNormal,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "The Audio Ayatori driver control interface could not be opened.");
        }

        return handle;
    }

    private static string FindFirstDeviceInterface(Guid interfaceId)
    {
        using var deviceInfoSet = NativeMethods.SetupDiGetClassDevs(
            ref interfaceId,
            null,
            IntPtr.Zero,
            NativeMethods.DigcfPresent | NativeMethods.DigcfDeviceInterface);
        if (deviceInfoSet.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        var interfaceData = new NativeMethods.SpDeviceInterfaceData
        {
            Size = checked((uint)Marshal.SizeOf<NativeMethods.SpDeviceInterfaceData>()),
        };
        if (!NativeMethods.SetupDiEnumDeviceInterfaces(
                deviceInfoSet,
                IntPtr.Zero,
                ref interfaceId,
                0,
                ref interfaceData))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NativeMethods.ErrorNoMoreItems)
            {
                throw new FileNotFoundException(
                    "The Audio Ayatori virtual-cable driver is not installed or its control device is unavailable.");
            }

            throw new Win32Exception(error);
        }

        _ = NativeMethods.SetupDiGetDeviceInterfaceDetail(
            deviceInfoSet,
            ref interfaceData,
            IntPtr.Zero,
            0,
            out var requiredSize,
            IntPtr.Zero);
        var sizeError = Marshal.GetLastWin32Error();
        if (requiredSize == 0 || sizeError != NativeMethods.ErrorInsufficientBuffer)
        {
            throw new Win32Exception(sizeError);
        }

        var detailBuffer = Marshal.AllocHGlobal(checked((int)requiredSize));
        try
        {
            // sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W) is 8 on x64 and 6 on
            // x86. DevicePath itself begins immediately after the DWORD.
            Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
            if (!NativeMethods.SetupDiGetDeviceInterfaceDetail(
                    deviceInfoSet,
                    ref interfaceData,
                    detailBuffer,
                    requiredSize,
                    out _,
                    IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, sizeof(uint)))
                ?? throw new InvalidDataException("SetupAPI returned an empty device-interface path.");
        }
        finally
        {
            Marshal.FreeHGlobal(detailBuffer);
        }
    }

    private static uint Invoke(
        SafeFileHandle handle,
        uint controlCode,
        byte[] input,
        byte[]? output)
    {
        if (!NativeMethods.DeviceIoControl(
                handle,
                controlCode,
                input,
                checked((uint)input.Length),
                output,
                checked((uint)(output?.Length ?? 0)),
                out var bytesReturned,
                IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return bytesReturned;
    }

    private static class NativeMethods
    {
        internal const uint GenericRead = 0x80000000;
        internal const uint GenericWrite = 0x40000000;
        internal const uint FileShareRead = 0x00000001;
        internal const uint FileShareWrite = 0x00000002;
        internal const uint OpenExisting = 3;
        internal const uint FileAttributeNormal = 0x00000080;
        internal const uint DigcfPresent = 0x00000002;
        internal const uint DigcfDeviceInterface = 0x00000010;
        internal const int ErrorInsufficientBuffer = 122;
        internal const int ErrorNoMoreItems = 259;

        [StructLayout(LayoutKind.Sequential)]
        internal struct SpDeviceInterfaceData
        {
            internal uint Size;
            internal Guid InterfaceClassGuid;
            internal uint Flags;
            internal UIntPtr Reserved;
        }

        internal sealed class SafeDeviceInfoSetHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            private SafeDeviceInfoSetHandle()
                : base(ownsHandle: true)
            {
            }

            protected override bool ReleaseHandle() =>
                SetupDiDestroyDeviceInfoList(handle);
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeDeviceInfoSetHandle SetupDiGetClassDevs(
            ref Guid classGuid,
            string? enumerator,
            IntPtr parentWindow,
            uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiEnumDeviceInterfaces(
            SafeDeviceInfoSetHandle deviceInfoSet,
            IntPtr deviceInfoData,
            ref Guid interfaceClassGuid,
            uint memberIndex,
            ref SpDeviceInterfaceData deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiGetDeviceInterfaceDetail(
            SafeDeviceInfoSetHandle deviceInfoSet,
            ref SpDeviceInterfaceData deviceInterfaceData,
            IntPtr deviceInterfaceDetailData,
            uint deviceInterfaceDetailDataSize,
            out uint requiredSize,
            IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFile(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeviceIoControl(
            SafeFileHandle device,
            uint ioControlCode,
            byte[] inputBuffer,
            uint inputBufferSize,
            byte[]? outputBuffer,
            uint outputBufferSize,
            out uint bytesReturned,
            IntPtr overlapped);
    }
}
