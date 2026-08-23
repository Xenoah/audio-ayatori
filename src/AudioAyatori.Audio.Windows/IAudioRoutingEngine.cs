using AudioAyatori.Core.Models;

namespace AudioAyatori.Audio.Windows;

public interface IAudioRoutingEngine : IAsyncDisposable
{
    AudioEngineSnapshot Snapshot { get; }

    event EventHandler<AudioEngineSnapshot>? SnapshotChanged;

    Task StartAsync(
        AudioProfile profile,
        AudioEngineSettings? settings = null,
        CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
