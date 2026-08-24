using System.Buffers.Binary;
using System.Text;

namespace AudioAyatori.DriverClient;

/// <summary>
/// The managed mirror of driver/AudioAyatori.Driver/Public.h. Keep all ABI
/// values and byte offsets here so an ABI review does not spread through the
/// service or WPF application.
/// </summary>
public static class DriverIoctl
{
    public const uint AbiVersion = 1;
    public const int MaximumCableCount = 8;
    public const int MaximumNameCharacters = 64;

    public static readonly Guid DeviceInterfaceId =
        new("9D733C8C-5A4D-4B3C-AF1B-4AF078E97735");

    public const uint CreateCable =
        (0x22u << 16) | (3u << 14) | (0x800u << 2);

    public const uint ListCables =
        (0x22u << 16) | (3u << 14) | (0x801u << 2);

    public const uint RemoveCable =
        (0x22u << 16) | (3u << 14) | (0x802u << 2);

    public const uint GetStats =
        (0x22u << 16) | (3u << 14) | (0x803u << 2);

    public const int ListInputSize = 8;
    public const int CreateInputSize = 152;
    public const int RemoveInputSize = 24;
    public const int ListOutputHeaderSize = 16;
    public const int CableRecordSize = 164;
    public const int MaximumListOutputSize =
        ListOutputHeaderSize + (MaximumCableCount * CableRecordSize);

    public static byte[] BuildListInput()
    {
        var bytes = new byte[ListInputSize];
        WriteHeader(bytes, ListInputSize);
        return bytes;
    }

    public static byte[] BuildCreateInput(VirtualCableDefinition cable)
    {
        ArgumentNullException.ThrowIfNull(cable);
        ValidatePortId(cable.PortId);
        ValidateName(cable.Name);

        var bytes = new byte[CreateInputSize];
        WriteHeader(bytes, CreateInputSize);
        cable.PortId.TryWriteBytes(bytes.AsSpan(8, 16));

        // WCHAR Name[64] is a bounded field, not an unbounded C string. An
        // exactly 64-character name therefore remains representable.
        Encoding.Unicode.GetBytes(cable.Name.AsSpan(), bytes.AsSpan(24, 128));
        return bytes;
    }

    public static byte[] BuildRemoveInput(Guid portId)
    {
        ValidatePortId(portId);
        var bytes = new byte[RemoveInputSize];
        WriteHeader(bytes, RemoveInputSize);
        portId.TryWriteBytes(bytes.AsSpan(8, 16));
        return bytes;
    }

    public static IReadOnlyList<VirtualCableInfo> ParseListOutput(
        ReadOnlySpan<byte> bytes,
        int bytesReturned)
    {
        if (bytesReturned < ListOutputHeaderSize || bytesReturned > bytes.Length)
        {
            throw new InvalidDataException("The driver returned an invalid cable-list size.");
        }

        var returned = bytes[..bytesReturned];
        var size = ReadUInt32(returned, 0);
        var version = ReadUInt32(returned, 4);
        var count = ReadUInt32(returned, 8);
        var requiredSize = ReadUInt32(returned, 12);

        if (size < ListOutputHeaderSize || version != AbiVersion)
        {
            throw new InvalidDataException("The driver returned an unsupported cable-list header.");
        }

        if (count > MaximumCableCount)
        {
            throw new InvalidDataException("The driver returned more cables than the ABI permits.");
        }

        var expectedSize = checked(ListOutputHeaderSize + ((int)count * CableRecordSize));
        if (requiredSize < expectedSize || bytesReturned < expectedSize)
        {
            throw new InvalidDataException("The driver returned a truncated cable list.");
        }

        var result = new List<VirtualCableInfo>((int)count);
        for (var index = 0; index < count; index++)
        {
            var offset = checked(ListOutputHeaderSize + ((int)index * CableRecordSize));
            var record = returned.Slice(offset, CableRecordSize);
            var recordSize = ReadUInt32(record, 0);
            var recordVersion = ReadUInt32(record, 4);
            if (recordSize < CableRecordSize || recordVersion != AbiVersion)
            {
                throw new InvalidDataException($"Cable record {index} has an unsupported header.");
            }

            var portId = new Guid(record.Slice(8, 16));
            ValidatePortId(portId);
            var state = (VirtualCableState)ReadUInt32(record, 24);
            var activeRenderStreams = ReadUInt32(record, 28);
            var activeCaptureStreams = ReadUInt32(record, 32);
            var name = ReadBoundedUnicode(record.Slice(36, 128));
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidDataException($"Cable record {index} has no name.");
            }

            result.Add(new VirtualCableInfo(
                portId,
                name,
                48_000,
                2,
                state,
                activeRenderStreams,
                activeCaptureStreams));
        }

        return result;
    }

    private static void WriteHeader(Span<byte> destination, int size)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, checked((uint)size));
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], AbiVersion);
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> source, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(source[offset..]);

    private static string ReadBoundedUnicode(ReadOnlySpan<byte> bytes)
    {
        var characterCount = bytes.Length / 2;
        var terminator = characterCount;
        for (var index = 0; index < characterCount; index++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(bytes[(index * 2)..]) == 0)
            {
                terminator = index;
                break;
            }
        }

        return Encoding.Unicode.GetString(bytes[..(terminator * 2)]);
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaximumNameCharacters)
        {
            throw new ArgumentOutOfRangeException(
                nameof(name),
                $"Cable names must contain 1 to {MaximumNameCharacters} characters.");
        }

        if (name.Any(char.IsControl))
        {
            throw new ArgumentException("Cable names cannot contain control characters.", nameof(name));
        }
    }

    private static void ValidatePortId(Guid portId)
    {
        if (portId == Guid.Empty)
        {
            throw new ArgumentException("A non-empty cable ID is required.", nameof(portId));
        }
    }
}
