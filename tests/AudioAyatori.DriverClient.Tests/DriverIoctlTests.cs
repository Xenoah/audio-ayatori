using System.Buffers.Binary;
using System.Text;
using AudioAyatori.DriverClient;

namespace AudioAyatori.DriverClient.Tests;

public sealed class DriverIoctlTests
{
    [Fact]
    public void ControlCodesMatchPublicHeader()
    {
        Assert.Equal(0x0022E000u, DriverIoctl.CreateCable);
        Assert.Equal(0x0022E004u, DriverIoctl.ListCables);
        Assert.Equal(0x0022E008u, DriverIoctl.RemoveCable);
        Assert.Equal(0x0022E00Cu, DriverIoctl.GetStats);
    }

    [Fact]
    public void CreateInputUsesVersionedPack4Layout()
    {
        var id = Guid.Parse("33221100-5544-7766-8899-aabbccddeeff");
        var bytes = DriverIoctl.BuildCreateInput(new VirtualCableDefinition(id, "Cable A"));

        Assert.Equal(152, bytes.Length);
        Assert.Equal(152u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(id, new Guid(bytes.AsSpan(8, 16)));
        Assert.Equal("Cable A", ReadName(bytes.AsSpan(24, 128)));
    }

    [Fact]
    public void ListOutputParsesEveryFixedRecordField()
    {
        var id = Guid.NewGuid();
        var output = new byte[DriverIoctl.ListOutputHeaderSize + DriverIoctl.CableRecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(output, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12), (uint)output.Length);

        var record = output.AsSpan(16);
        BinaryPrimitives.WriteUInt32LittleEndian(record, DriverIoctl.CableRecordSize);
        BinaryPrimitives.WriteUInt32LittleEndian(record[4..], 1);
        id.TryWriteBytes(record[8..24]);
        BinaryPrimitives.WriteUInt32LittleEndian(record[24..], (uint)VirtualCableState.Ready);
        BinaryPrimitives.WriteUInt32LittleEndian(record[28..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(record[32..], 3);
        Encoding.Unicode.GetBytes("Cable B", record[36..]);

        var cable = Assert.Single(DriverIoctl.ParseListOutput(output, output.Length));
        Assert.Equal(id, cable.PortId);
        Assert.Equal("Cable B", cable.Name);
        Assert.Equal(VirtualCableState.Ready, cable.State);
        Assert.Equal(2u, cable.ActiveRenderStreams);
        Assert.Equal(3u, cable.ActiveCaptureStreams);
        Assert.Equal(48_000, cable.SampleRate);
        Assert.Equal(2, cable.Channels);
    }

    [Fact]
    public void TruncatedListIsRejected()
    {
        var output = new byte[DriverIoctl.ListOutputHeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(output, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(
            output.AsSpan(12),
            DriverIoctl.ListOutputHeaderSize + DriverIoctl.CableRecordSize);

        Assert.Throws<InvalidDataException>(() =>
            DriverIoctl.ParseListOutput(output, output.Length));
    }

    [Fact]
    public void CreateInputRejectsControlCharacters()
    {
        Assert.Throws<ArgumentException>(() =>
            DriverIoctl.BuildCreateInput(
                new VirtualCableDefinition(Guid.NewGuid(), "Cable\rName")));
    }

    private static string ReadName(ReadOnlySpan<byte> bytes)
    {
        var decoded = Encoding.Unicode.GetString(bytes);
        var terminator = decoded.IndexOf('\0');
        return terminator < 0 ? decoded : decoded[..terminator];
    }
}
