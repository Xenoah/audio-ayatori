namespace AudioAyatori.Audio.Windows;

public sealed record AudioEngineSettings
{
    public int MixSampleRate { get; init; } = 48_000;

    public int MixChannels { get; init; } = 2;

    public int CaptureBufferMilliseconds { get; init; } = 20;

    public int RenderFallbackLatencyMilliseconds { get; init; } = 20;

    public int RouteBufferMilliseconds { get; init; } = 250;

    public bool TryLowLatency { get; init; } = true;

    public bool LimitOutput { get; init; } = true;

    public void Validate()
    {
        if (MixSampleRate is < 8_000 or > 384_000)
        {
            throw new ArgumentOutOfRangeException(nameof(MixSampleRate));
        }

        // NAudio.Extras currently performs same-channel and mono/stereo
        // conversion only. Wider channel matrices belong to the native engine lane.
        if (MixChannels is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(MixChannels));
        }

        if (CaptureBufferMilliseconds is < 2 or > 2_000)
        {
            throw new ArgumentOutOfRangeException(nameof(CaptureBufferMilliseconds));
        }

        if (RenderFallbackLatencyMilliseconds is < 2 or > 2_000)
        {
            throw new ArgumentOutOfRangeException(nameof(RenderFallbackLatencyMilliseconds));
        }

        if (RouteBufferMilliseconds is < 20 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(RouteBufferMilliseconds));
        }
    }
}
