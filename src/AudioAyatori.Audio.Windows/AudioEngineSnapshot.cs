namespace AudioAyatori.Audio.Windows;

public sealed record EndpointRuntimeStatus(
    string DeviceId,
    string DeviceName,
    EndpointFlow Flow,
    bool LowLatencyActive,
    int LatencyMilliseconds,
    string? FallbackReason);

public sealed record AudioEngineSnapshot(
    bool IsRunning,
    DateTimeOffset? StartedAt,
    IReadOnlyList<EndpointRuntimeStatus> Endpoints,
    string? LastError)
{
    public static AudioEngineSnapshot Stopped { get; } =
        new(false, null, Array.Empty<EndpointRuntimeStatus>(), null);
}
