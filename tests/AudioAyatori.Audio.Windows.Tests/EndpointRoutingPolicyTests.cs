using AudioAyatori.Audio.Windows;
using AudioAyatori.Core.Models;
using NAudio.Extras;
using NAudio.Wave;

namespace AudioAyatori.Audio.Windows.Tests;

public sealed class EndpointRoutingPolicyTests
{
    public static TheoryData<EndpointFlow, NodeKind, bool> CompatibilityCases => new()
    {
        { EndpointFlow.Capture, NodeKind.Capture, true },
        { EndpointFlow.Capture, NodeKind.Loopback, false },
        { EndpointFlow.Capture, NodeKind.Render, false },
        { EndpointFlow.Capture, NodeKind.Mixer, false },
        { EndpointFlow.Render, NodeKind.Capture, false },
        { EndpointFlow.Render, NodeKind.Loopback, true },
        { EndpointFlow.Render, NodeKind.Render, true },
        { EndpointFlow.Render, NodeKind.Mixer, false },
    };

    [Theory]
    [MemberData(nameof(CompatibilityCases))]
    public void Supports_MapsEndpointFlowToGraphRole(
        EndpointFlow flow,
        NodeKind kind,
        bool expected)
    {
        Assert.Equal(expected, EndpointRoutingPolicy.Supports(flow, kind));
    }

    [Theory]
    [InlineData(NodeKind.Capture, EndpointFlow.Capture)]
    [InlineData(NodeKind.Loopback, EndpointFlow.Render)]
    [InlineData(NodeKind.Render, EndpointFlow.Render)]
    public void GetRequiredFlow_ReturnsNativeWasapiFlow(
        NodeKind kind,
        EndpointFlow expected)
    {
        Assert.Equal(expected, EndpointRoutingPolicy.GetRequiredFlow(kind));
    }

    [Fact]
    public void GetRequiredFlow_RejectsMixer()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EndpointRoutingPolicy.GetRequiredFlow(NodeKind.Mixer));
    }

    [Theory]
    [InlineData("CABLE Output (VB-Audio Virtual Cable)", null)]
    [InlineData("Speakers", "VB-Audio VoiceMeeter VAIO")]
    [InlineData("VOICEmeeter AUX Input", "Audio Endpoint")]
    [InlineData("Audio Ayatori Render", null)]
    public void IsVirtualEndpoint_RecognizesKnownVirtualDrivers(
        string friendlyName,
        string? deviceName)
    {
        Assert.True(EndpointRoutingPolicy.IsVirtualEndpoint(friendlyName, deviceName));
    }

    [Theory]
    [InlineData("Speakers (Realtek(R) Audio)", "Realtek High Definition Audio")]
    [InlineData("Microphone (USB Audio Device)", "USB Audio Device")]
    [InlineData(null, null)]
    public void IsVirtualEndpoint_DoesNotFlagOrdinaryHardware(
        string? friendlyName,
        string? deviceName)
    {
        Assert.False(EndpointRoutingPolicy.IsVirtualEndpoint(friendlyName, deviceName));
    }

    [Fact]
    public void Descriptor_ExposesActionsUsedByThePicker()
    {
        var endpoint = new AudioEndpointDescriptor(
            "render-id",
            "CABLE Input",
            EndpointFlow.Render,
            IsDefault: false,
            IsVirtual: true);

        Assert.False(endpoint.Supports(NodeKind.Capture));
        Assert.True(endpoint.Supports(NodeKind.Loopback));
        Assert.True(endpoint.Supports(NodeKind.Render));
        Assert.Equal("Loopback / Render", endpoint.SupportedUsesLabel);
    }

    [Fact]
    public void ContinuousProvider_FillsCaptureGapsWithoutEndingPlayback()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2);
        var mixer = new RealtimeCaptureMixer(format, TimeSpan.Zero);
        var provider = new ContinuousRealtimeSampleProvider(mixer);
        var samples = Enumerable.Repeat(1f, 256).ToArray();

        mixer.Start();
        var read = provider.Read(samples);

        Assert.Equal(samples.Length, read);
        Assert.All(samples, sample => Assert.Equal(0f, sample));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(6, true)]
    [InlineData(8, true)]
    public void CaptureFormatPolicy_NormalizesOnlyWideEndpoints(
        int sourceChannels,
        bool expectsRequestedFormat)
    {
        var sourceFormat = WaveFormat.CreateIeeeFloatWaveFormat(96_000, sourceChannels);
        var settings = new AudioEngineSettings
        {
            MixSampleRate = 48_000,
            MixChannels = 2,
        };

        var requestedFormat = CaptureFormatPolicy.GetRequestedFormat(sourceFormat, settings);

        if (!expectsRequestedFormat)
        {
            Assert.Null(requestedFormat);
            return;
        }

        Assert.NotNull(requestedFormat);
        Assert.Equal(settings.MixSampleRate, requestedFormat.SampleRate);
        Assert.Equal(settings.MixChannels, requestedFormat.Channels);
        Assert.Equal(WaveFormatEncoding.IeeeFloat, requestedFormat.Encoding);
    }
}
