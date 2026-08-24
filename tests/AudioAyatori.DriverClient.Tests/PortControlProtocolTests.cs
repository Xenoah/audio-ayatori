using AudioAyatori.DriverClient;

namespace AudioAyatori.DriverClient.Tests;

public sealed class PortControlProtocolTests
{
    [Fact]
    public void ExistingCreateSchemaDeserializes()
    {
        var requestId = Guid.NewGuid();
        var request = PortControlProtocol.DeserializeRequest(
            $$"""
            {"requestId":"{{requestId}}","operation":"create","name":"Cable 1","sampleRate":48000,"channels":2}
            """);

        Assert.Equal(requestId, request.RequestId);
        Assert.Equal("create", request.Operation);
        Assert.Equal("Cable 1", request.Name);
        Assert.Equal(48_000, request.SampleRate);
        Assert.Equal(2, request.Channels);
    }

    [Fact]
    public void UnknownPropertiesAreRetainedForStrictServiceValidation()
    {
        var request = PortControlProtocol.DeserializeRequest(
            $$"""
            {"requestId":"{{Guid.NewGuid()}}","operation":"list","unexpected":true}
            """);

        Assert.NotNull(request.UnrecognizedProperties);
        Assert.True(request.UnrecognizedProperties.ContainsKey("unexpected"));
    }

    [Fact]
    public void ResponseRoundTripsPortIdAndFixedFormat()
    {
        var requestId = Guid.NewGuid();
        var portId = Guid.NewGuid();
        var original = PortControlResponse.Success(
            requestId,
            [new VirtualCableInfo(
                portId,
                "Cable",
                48_000,
                2,
                VirtualCableState.Ready,
                0,
                0)]);

        var response = PortControlProtocol.DeserializeResponse(
            PortControlProtocol.SerializeResponse(original));

        Assert.True(response.Ok);
        Assert.Equal(requestId, response.RequestId);
        Assert.Equal(portId, Assert.Single(response.Ports).PortId);
    }
}
