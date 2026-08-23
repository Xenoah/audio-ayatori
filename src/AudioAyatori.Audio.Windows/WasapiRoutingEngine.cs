using NAudio.CoreAudioApi;
using NAudio.Extras;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using AudioAyatori.Core.Compilation;
using AudioAyatori.Core.Models;

namespace AudioAyatori.Audio.Windows;

/// <summary>
/// User-mode MVP router. It deliberately consumes only standard Windows audio
/// endpoints; creation of new endpoints belongs to the separate ACX driver lane.
/// </summary>
public sealed class WasapiRoutingEngine : IAudioRoutingEngine
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RuntimeGraph? _runtime;

    public AudioEngineSnapshot Snapshot { get; private set; } =
        AudioEngineSnapshot.Stopped;

    public event EventHandler<AudioEngineSnapshot>? SnapshotChanged;

    public async Task StartAsync(
        AudioProfile profile,
        AudioEngineSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        settings ??= new AudioEngineSettings();
        settings.Validate();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_runtime is not null)
            {
                throw new InvalidOperationException("The audio engine is already running.");
            }

            RuntimeGraph? candidate = null;
            try
            {
                candidate = RuntimeGraph.Build(
                    profile,
                    settings,
                    exception => QueueRuntimeFault(candidate, exception));
                _runtime = candidate;
                candidate.Start();
                SetSnapshot(candidate.CreateSnapshot());
            }
            catch (Exception exception)
            {
                if (ReferenceEquals(_runtime, candidate))
                {
                    _runtime = null;
                }

                if (candidate is not null)
                {
                    try
                    {
                        await candidate.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception cleanupException)
                    {
                        SetSnapshot(new AudioEngineSnapshot(
                            false,
                            null,
                            Array.Empty<EndpointRuntimeStatus>(),
                            $"{exception.Message} Cleanup: {cleanupException.Message}"));
                        throw new AggregateException(exception, cleanupException);
                    }
                }

                SetSnapshot(new AudioEngineSnapshot(
                    false,
                    null,
                    Array.Empty<EndpointRuntimeStatus>(),
                    exception.Message));
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_runtime is null)
            {
                SetSnapshot(AudioEngineSnapshot.Stopped);
                return;
            }

            var runtime = _runtime;
            _runtime = null;
            try
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
                SetSnapshot(AudioEngineSnapshot.Stopped);
            }
            catch (Exception exception)
            {
                SetSnapshot(new AudioEngineSnapshot(
                    false,
                    null,
                    Array.Empty<EndpointRuntimeStatus>(),
                    exception.Message));
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private void SetSnapshot(AudioEngineSnapshot snapshot)
    {
        Snapshot = snapshot;
        if (SnapshotChanged is not { } handlers)
        {
            return;
        }

        // A presentation-layer failure must never turn an initialized audio
        // runtime into a failed or leaked runtime.
        foreach (EventHandler<AudioEngineSnapshot> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, snapshot);
            }
            catch
            {
                // Event subscribers own their diagnostics. Audio state remains valid.
            }
        }
    }

    private void QueueRuntimeFault(RuntimeGraph? source, Exception exception)
    {
        if (source is null)
        {
            return;
        }

        _ = Task.Run(() => HandleRuntimeFaultAsync(source, exception));
    }

    private async Task HandleRuntimeFaultAsync(RuntimeGraph source, Exception exception)
    {
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (!ReferenceEquals(_runtime, source))
            {
                return;
            }

            _runtime = null;
            var message = exception.Message;
            try
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                message += $" Cleanup: {cleanupException.Message}";
            }

            SetSnapshot(new AudioEngineSnapshot(
                false,
                null,
                Array.Empty<EndpointRuntimeStatus>(),
                message));
        }
        finally
        {
            try
            {
                _gate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Application shutdown won the race with a queued fault.
            }
        }
    }

    private sealed class RuntimeGraph : IAsyncDisposable
    {
        private readonly MMDeviceEnumerator _enumerator;
        private readonly Dictionary<Guid, CaptureRuntime> _captures;
        private readonly List<RenderRuntime> _renders;
        private readonly List<MMDevice> _devices;
        private bool _started;

        private RuntimeGraph(
            MMDeviceEnumerator enumerator,
            Dictionary<Guid, CaptureRuntime> captures,
            List<RenderRuntime> renders,
            List<MMDevice> devices)
        {
            _enumerator = enumerator;
            _captures = captures;
            _renders = renders;
            _devices = devices;
        }

        public static RuntimeGraph Build(
            AudioProfile profile,
            AudioEngineSettings settings,
            Action<Exception> onFault)
        {
            var compiled = new GraphCompiler().Compile(profile);
            var nodes = profile.Nodes.ToDictionary(node => node.Id);
            var enumerator = new MMDeviceEnumerator();
            var devices = new List<MMDevice>();
            var captures = new Dictionary<Guid, CaptureRuntime>();
            var renders = new List<RenderRuntime>();

            try
            {
                var usedSourceIds = compiled.Routes
                    .Where(route => !route.Muted)
                    .Select(route => route.SourceNodeId)
                    .Distinct();

                foreach (var sourceId in usedSourceIds)
                {
                    var node = nodes[sourceId];
                    var device = GetRequiredDevice(enumerator, devices, node);
                    captures.Add(sourceId, CaptureRuntime.Create(
                        node,
                        device,
                        settings,
                        onFault));
                }

                foreach (var mix in compiled.RenderMixes.Where(mix =>
                             mix.Inputs.Any(route => !route.Muted)))
                {
                    var renderNode = nodes[mix.RenderNodeId];
                    var device = GetRequiredDevice(enumerator, devices, renderNode);
                    var render = RenderRuntime.Create(
                        renderNode,
                        device,
                        mix.Inputs,
                        captures,
                        settings,
                        onFault);
                    renders.Add(render);
                }

                if (renders.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The graph has no audible source-to-render route.");
                }

                return new RuntimeGraph(enumerator, captures, renders, devices);
            }
            catch (Exception buildException)
            {
                var cleanupExceptions = new List<Exception>();

                void TryCleanup(Action cleanup)
                {
                    try
                    {
                        cleanup();
                    }
                    catch (Exception cleanupException)
                    {
                        cleanupExceptions.Add(cleanupException);
                    }
                }

                foreach (var render in renders)
                {
                    TryCleanup(() => render.DisposeAsync().AsTask().GetAwaiter().GetResult());
                }

                foreach (var capture in captures.Values)
                {
                    TryCleanup(() => capture.DisposeAsync().AsTask().GetAwaiter().GetResult());
                }

                foreach (var device in devices)
                {
                    TryCleanup(device.Dispose);
                }

                TryCleanup(enumerator.Dispose);

                if (cleanupExceptions.Count > 0)
                {
                    cleanupExceptions.Insert(0, buildException);
                    throw new AggregateException(
                        "Audio graph construction and cleanup both failed.",
                        cleanupExceptions);
                }

                throw;
            }
        }

        public void Start()
        {
            // Arm every paced mixer before sources begin producing samples.
            foreach (var render in _renders)
            {
                render.Mixer.Start();
            }

            // Captures must be live before playback pulls its first buffer. Starting
            // players first can let a streaming provider report end-of-stream while
            // the selected microphone or virtual cable has not delivered a packet yet.
            foreach (var capture in _captures.Values)
            {
                capture.Recorder.StartRecording();
            }

            foreach (var render in _renders)
            {
                render.Player.Play();
            }

            _started = true;
        }

        public AudioEngineSnapshot CreateSnapshot()
        {
            var statuses = new List<EndpointRuntimeStatus>();
            statuses.AddRange(_captures.Values.Select(capture => new EndpointRuntimeStatus(
                capture.Node.DeviceId!,
                capture.Node.Name,
                EndpointFlow.Capture,
                capture.Recorder.LowLatencyActive,
                capture.Recorder.LatencyMilliseconds,
                capture.Recorder.LowLatencyUnavailableReason)));
            statuses.AddRange(_renders.Select(render => new EndpointRuntimeStatus(
                render.Node.DeviceId!,
                render.Node.Name,
                EndpointFlow.Render,
                render.Player.LowLatencyActive,
                render.Player.LatencyMilliseconds,
                render.Player.LowLatencyUnavailableReason)));

            return new AudioEngineSnapshot(
                _started,
                _started ? DateTimeOffset.UtcNow : null,
                statuses,
                null);
        }

        public async ValueTask DisposeAsync()
        {
            var errors = new List<Exception>();
            foreach (var capture in _captures.Values)
            {
                try
                {
                    capture.Recorder.StopRecording();
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }

            foreach (var render in _renders)
            {
                try
                {
                    render.Player.Stop();
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }

            foreach (var capture in _captures.Values)
            {
                try
                {
                    await capture.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }

            foreach (var render in _renders)
            {
                try
                {
                    await render.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }

            foreach (var device in _devices)
            {
                try
                {
                    device.Dispose();
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }

            try
            {
                _enumerator.Dispose();
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
            if (errors.Count > 0)
            {
                throw new AggregateException("One or more audio resources could not be stopped cleanly.", errors);
            }
        }

        private static MMDevice GetRequiredDevice(
            MMDeviceEnumerator enumerator,
            ICollection<MMDevice> devices,
            AudioNode node)
        {
            if (string.IsNullOrWhiteSpace(node.DeviceId))
            {
                throw new InvalidOperationException(
                    $"Node '{node.Name}' does not reference a Windows audio endpoint.");
            }

            var device = enumerator.GetDevice(node.DeviceId);
            devices.Add(device);

            if (device.State != DeviceState.Active)
            {
                throw new InvalidOperationException(
                    $"Node '{node.Name}' references an endpoint that is no longer active. " +
                    "Refresh the endpoint list and select an active device.");
            }

            var endpointFlow = device.DataFlow switch
            {
                DataFlow.Capture => EndpointFlow.Capture,
                DataFlow.Render => EndpointFlow.Render,
                _ => throw new InvalidOperationException(
                    $"Endpoint '{device.FriendlyName}' has unsupported data flow '{device.DataFlow}'."),
            };
            if (!EndpointRoutingPolicy.Supports(endpointFlow, node.Kind))
            {
                var expectedFlow = EndpointRoutingPolicy.GetRequiredFlow(node.Kind);
                throw new InvalidOperationException(
                    $"Node '{node.Name}' requires a {expectedFlow} endpoint, " +
                    $"but '{device.FriendlyName}' is {device.DataFlow}.");
            }

            return device;
        }
    }

    private sealed class CaptureRuntime : IAsyncDisposable
    {
        private readonly List<CaptureMixerInput> _feeds = [];

        private CaptureRuntime(
            AudioNode node,
            WasapiRecorder recorder,
            Action<Exception> onFault)
        {
            Node = node;
            Recorder = recorder;
            Recorder.DataAvailable += OnDataAvailable;
            Recorder.RecordingStopped += (_, eventArgs) =>
            {
                if (eventArgs.Exception is { } exception)
                {
                    onFault(exception);
                }
            };
        }

        public AudioNode Node { get; }

        public WasapiRecorder Recorder { get; }

        public static CaptureRuntime Create(
            AudioNode node,
            MMDevice device,
            AudioEngineSettings settings,
            Action<Exception> onFault)
        {
            using var audioClient = device.CreateAudioClient();
            var requestedFormat = CaptureFormatPolicy.GetRequestedFormat(
                audioClient.MixFormat,
                settings);

            var builder = new WasapiRecorderBuilder()
                .WithDevice(device)
                .WithSharedMode()
                .WithBufferLength(settings.CaptureBufferMilliseconds)
                .WithMmcssThreadPriority("Pro Audio");

            if (requestedFormat is not null)
            {
                // CaptureMixerInput currently supports identical channel counts
                // and mono/stereo conversion only. Let WASAPI's shared-mode
                // AutoConvertPcm path downmix wider hardware/virtual endpoints.
                builder.WithFormat(requestedFormat);
            }

            if (node.Kind == NodeKind.Loopback)
            {
                builder.WithLoopbackCapture().WithPollingSync();
            }
            else
            {
                builder.WithEventSync();
                if (settings.TryLowLatency)
                {
                    builder.WithLowLatency();
                }
            }

            return new CaptureRuntime(node, builder.Build(), onFault);
        }

        public void AddFeed(CaptureMixerInput input) => _feeds.Add(input);

        public async ValueTask DisposeAsync()
        {
            Recorder.DataAvailable -= OnDataAvailable;
            await Recorder.DisposeAsync().ConfigureAwait(false);
        }

        private void OnDataAvailable(
            ReadOnlySpan<byte> data,
            AudioClientBufferFlags _,
            long __,
            long ___)
        {
            foreach (var feed in _feeds)
            {
                feed.AddSamples(data);
            }
        }
    }

    private sealed class RenderRuntime : IAsyncDisposable
    {
        private RenderRuntime(
            AudioNode node,
            RealtimeCaptureMixer mixer,
            WasapiPlayer player,
            Action<Exception> onFault)
        {
            Node = node;
            Mixer = mixer;
            Player = player;
            Player.PlaybackStopped += (_, eventArgs) =>
            {
                if (eventArgs.Exception is { } exception)
                {
                    onFault(exception);
                }
            };
        }

        public AudioNode Node { get; }

        public RealtimeCaptureMixer Mixer { get; }

        public WasapiPlayer Player { get; }

        public static RenderRuntime Create(
            AudioNode node,
            MMDevice device,
            IReadOnlyList<CompiledAudioRoute> routes,
            IReadOnlyDictionary<Guid, CaptureRuntime> captures,
            AudioEngineSettings settings,
            Action<Exception> onFault)
        {
            var format = WaveFormat.CreateIeeeFloatWaveFormat(
                settings.MixSampleRate,
                settings.MixChannels);
            var mixer = new RealtimeCaptureMixer(format, TimeSpan.Zero);

            foreach (var route in routes.Where(route => !route.Muted))
            {
                var capture = captures[route.SourceNodeId];
                var linearGain = (float)Math.Pow(10d, route.GainDb / 20d);
                var input = mixer.AddInput(
                    capture.Recorder.WaveFormat,
                    provider => new VolumeSampleProvider(provider) { Volume = linearGain },
                    TimeSpan.FromMilliseconds(settings.RouteBufferMilliseconds));
                capture.AddFeed(input);
            }

            ISampleProvider output = new ContinuousRealtimeSampleProvider(mixer);
            if (settings.LimitOutput)
            {
                output = new LimitedSampleProvider(output);
            }

            var builder = new WasapiPlayerBuilder()
                .WithDevice(device)
                .WithSharedMode()
                .WithEventSync()
                .WithLatency(settings.RenderFallbackLatencyMilliseconds)
                .WithMmcssThreadPriority("Pro Audio");

            if (settings.TryLowLatency)
            {
                builder.WithLowLatency();
            }

            var player = builder.Build();
            player.Init(new SampleToWaveProvider(output));
            return new RenderRuntime(node, mixer, player, onFault);
        }

        public async ValueTask DisposeAsync() =>
            await Player.DisposeAsync().ConfigureAwait(false);
    }
}
