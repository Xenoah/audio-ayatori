using System.Buffers.Binary;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Extras;

const int SampleRate = 48_000;
const int Channels = 2;
const int BitsPerSample = 32;

var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    WriteIndented = false,
};

try
{
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
    {
        throw new PlatformNotSupportedException("Windows 10 2004 or later is required.");
    }

    if (args.Length == 0)
    {
        throw new ArgumentException("Command is required: list, loopback, or hold.");
    }

    var command = args[0].ToLowerInvariant();
    var options = ParseOptions(args.Skip(1));
    object result = command switch
    {
        "list" => ListEndpoints(),
        "loopback" => await RunLoopbackAsync(options),
        "hold" => await HoldEndpointsAsync(options),
        _ => throw new ArgumentException($"Unknown command '{command}'. Expected list, loopback, or hold."),
    };

    Console.Out.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    Environment.ExitCode = 2;
}

static Dictionary<string, string> ParseOptions(IEnumerable<string> arguments)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    using var iterator = arguments.GetEnumerator();
    while (iterator.MoveNext())
    {
        var token = iterator.Current;
        if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length == 2)
        {
            throw new ArgumentException($"Invalid option '{token}'. Options use --name value.");
        }

        if (!iterator.MoveNext())
        {
            throw new ArgumentException($"Option '{token}' requires a value.");
        }

        if (!result.TryAdd(token[2..], iterator.Current))
        {
            throw new ArgumentException($"Option '{token}' was supplied more than once.");
        }
    }

    return result;
}

static IReadOnlyList<object> ListEndpoints()
{
    using var enumerator = new MMDeviceEnumerator();
    var endpoints = new List<object>();
    AddEndpoints(enumerator, DataFlow.Render, endpoints);
    AddEndpoints(enumerator, DataFlow.Capture, endpoints);
    return endpoints;
}

static void AddEndpoints(MMDeviceEnumerator enumerator, DataFlow flow, ICollection<object> destination)
{
    using var devices = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
    foreach (var device in devices)
    {
        using (device)
        using (var audioClient = device.CreateAudioClient())
        {
            var format = audioClient.MixFormat;
            destination.Add(new
            {
                id = device.ID,
                name = device.FriendlyName,
                flow = flow.ToString().ToLowerInvariant(),
                state = "active",
                sampleRate = format.SampleRate,
                channels = format.Channels,
                bitsPerSample = format.BitsPerSample,
                encoding = format.Encoding.ToString(),
            });
        }
    }
}

static async Task<object> RunLoopbackAsync(IReadOnlyDictionary<string, string> options)
{
    var renderSelector = GetRequiredOption(options, "render");
    var captureSelector = GetRequiredOption(options, "capture");
    var frames = GetIntOption(options, "frames", SampleRate * 2, SampleRate / 10, SampleRate * 60);
    var settleMilliseconds = GetIntOption(options, "settle-ms", 250, 50, 5_000);
    var tolerance = GetDoubleOption(options, "tolerance", 0d, 0d, 0.1d);

    using var enumerator = new MMDeviceEnumerator();
    using var renderDevice = FindEndpoint(enumerator, DataFlow.Render, renderSelector);
    using var captureDevice = FindEndpoint(enumerator, DataFlow.Capture, captureSelector);

    var format = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);
    var expected = CreatePrbsSamples(frames);
    var expectedBytes = FloatsToBytes(expected);
    var collector = new CaptureCollector(maximumBytes: (frames + SampleRate * 4) * format.BlockAlign);

    await using var recorder = new WasapiRecorderBuilder()
        .WithDevice(captureDevice)
        .WithSharedMode()
        .WithFormat(format)
        .WithEventSync()
        .WithBufferLength(20)
        .Build();
    recorder.DataAvailable += collector.OnDataAvailable;

    await using var player = new WasapiPlayerBuilder()
        .WithDevice(renderDevice)
        .WithSharedMode()
        .WithEventSync()
        .WithLatency(20)
        .Build();
    player.Init(new FiniteWaveProvider(format, expectedBytes));

    recorder.StartRecording();
    await Task.Delay(settleMilliseconds);
    player.Play();
    var playbackMilliseconds = (int)Math.Ceiling(frames * 1_000d / SampleRate);
    await Task.Delay(playbackMilliseconds + 750);
    player.Stop();
    await Task.Delay(100);
    recorder.StopRecording();
    recorder.DataAvailable -= collector.OnDataAvailable;

    var recordedBytes = collector.ToArray();
    ValidateCaptureFormat(recorder.WaveFormat, recordedBytes.Length);
    var recorded = BytesToFloats(recordedBytes);
    var match = FindSequence(recorded, expected, Channels, tolerance);
    if (!match.Success)
    {
        throw new InvalidOperationException(
            $"Bit-exact PRBS sequence was not recovered. Captured {recorded.Length / Channels} frames; " +
            $"best prefix={match.MatchedSamples}/{expected.Length} samples, max error={match.MaximumAbsoluteError:G9}.");
    }

    return new
    {
        ok = true,
        renderId = renderDevice.ID,
        renderName = renderDevice.FriendlyName,
        captureId = captureDevice.ID,
        captureName = captureDevice.FriendlyName,
        sampleRate = SampleRate,
        channels = Channels,
        frames,
        capturedFrames = recorded.Length / Channels,
        alignmentFrame = match.OffsetSamples / Channels,
        matchedSamples = match.MatchedSamples,
        maximumAbsoluteError = match.MaximumAbsoluteError,
        tolerance,
        droppedBytesAtCollectorLimit = collector.DroppedBytes,
    };
}

static async Task<object> HoldEndpointsAsync(IReadOnlyDictionary<string, string> options)
{
    var renderSelector = GetRequiredOption(options, "render");
    var captureSelector = GetRequiredOption(options, "capture");
    var seconds = GetIntOption(options, "seconds", 30, 1, 300);
    var readyFile = GetRequiredOption(options, "ready-file");

    using var enumerator = new MMDeviceEnumerator();
    using var renderDevice = FindEndpoint(enumerator, DataFlow.Render, renderSelector);
    using var captureDevice = FindEndpoint(enumerator, DataFlow.Capture, captureSelector);
    var format = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);
    var collector = new CaptureCollector(maximumBytes: SampleRate * format.BlockAlign);

    await using var recorder = new WasapiRecorderBuilder()
        .WithDevice(captureDevice)
        .WithSharedMode()
        .WithFormat(format)
        .WithEventSync()
        .WithBufferLength(20)
        .Build();
    recorder.DataAvailable += collector.OnDataAvailable;

    await using var player = new WasapiPlayerBuilder()
        .WithDevice(renderDevice)
        .WithSharedMode()
        .WithEventSync()
        .WithLatency(20)
        .Build();
    player.Init(new SilenceWaveProvider(format));

    recorder.StartRecording();
    player.Play();
    var fullReadyPath = Path.GetFullPath(readyFile);
    Directory.CreateDirectory(Path.GetDirectoryName(fullReadyPath)!);
    await File.WriteAllTextAsync(fullReadyPath, "ready");
    await Task.Delay(TimeSpan.FromSeconds(seconds));
    player.Stop();
    recorder.StopRecording();
    recorder.DataAvailable -= collector.OnDataAvailable;

    return new
    {
        ok = true,
        heldSeconds = seconds,
        renderId = renderDevice.ID,
        captureId = captureDevice.ID,
    };
}

static MMDevice FindEndpoint(MMDeviceEnumerator enumerator, DataFlow flow, string selector)
{
    using var devices = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
    var candidates = devices.ToArray();
    var exactId = candidates.Where(device => string.Equals(device.ID, selector, StringComparison.OrdinalIgnoreCase)).ToArray();
    var exactName = candidates.Where(device => string.Equals(device.FriendlyName, selector, StringComparison.OrdinalIgnoreCase)).ToArray();
    var partialName = candidates.Where(device => device.FriendlyName.Contains(selector, StringComparison.OrdinalIgnoreCase)).ToArray();
    var matches = exactId.Length > 0 ? exactId : exactName.Length > 0 ? exactName : partialName;
    if (matches.Length != 1)
    {
        foreach (var candidate in candidates)
        {
            if (!matches.Contains(candidate))
            {
                candidate.Dispose();
            }
        }

        var labels = string.Join(", ", matches.Select(device => $"'{device.FriendlyName}' ({device.ID})"));
        foreach (var match in matches)
        {
            match.Dispose();
        }

        throw new InvalidOperationException(
            matches.Length == 0
                ? $"No active {flow} endpoint matched '{selector}'."
                : $"Selector '{selector}' is ambiguous for {flow}: {labels}");
    }

    foreach (var candidate in candidates)
    {
        if (!ReferenceEquals(candidate, matches[0]))
        {
            candidate.Dispose();
        }
    }

    return matches[0];
}

static string GetRequiredOption(IReadOnlyDictionary<string, string> options, string name)
{
    if (!options.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
    {
        throw new ArgumentException($"--{name} is required.");
    }

    return value;
}

static int GetIntOption(IReadOnlyDictionary<string, string> options, string name, int fallback, int minimum, int maximum)
{
    if (!options.TryGetValue(name, out var value))
    {
        return fallback;
    }

    if (!int.TryParse(value, out var parsed) || parsed < minimum || parsed > maximum)
    {
        throw new ArgumentOutOfRangeException(name, $"--{name} must be between {minimum} and {maximum}.");
    }

    return parsed;
}

static double GetDoubleOption(IReadOnlyDictionary<string, string> options, string name, double fallback, double minimum, double maximum)
{
    if (!options.TryGetValue(name, out var value))
    {
        return fallback;
    }

    if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ||
        parsed < minimum || parsed > maximum)
    {
        throw new ArgumentOutOfRangeException(name, $"--{name} must be between {minimum} and {maximum}.");
    }

    return parsed;
}

static float[] CreatePrbsSamples(int frames)
{
    var samples = new float[checked(frames * Channels)];
    uint state = 0xA5C3_7F19u;
    for (var index = 0; index < samples.Length; index++)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        samples[index] = (state & 1u) == 0u ? -0.25f : 0.25f;
    }

    return samples;
}

static byte[] FloatsToBytes(ReadOnlySpan<float> samples)
{
    var bytes = new byte[checked(samples.Length * sizeof(float))];
    for (var index = 0; index < samples.Length; index++)
    {
        BinaryPrimitives.WriteInt32LittleEndian(
            bytes.AsSpan(index * sizeof(float), sizeof(float)),
            BitConverter.SingleToInt32Bits(samples[index]));
    }

    return bytes;
}

static float[] BytesToFloats(ReadOnlySpan<byte> bytes)
{
    var samples = new float[bytes.Length / sizeof(float)];
    for (var index = 0; index < samples.Length; index++)
    {
        var bits = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(index * sizeof(float), sizeof(float)));
        samples[index] = BitConverter.Int32BitsToSingle(bits);
    }

    return samples;
}

static void ValidateCaptureFormat(WaveFormat format, int byteCount)
{
    if (format.SampleRate != SampleRate || format.Channels != Channels || format.BitsPerSample != BitsPerSample)
    {
        throw new InvalidOperationException(
            $"Capture opened as {format.SampleRate} Hz/{format.Channels} ch/{format.BitsPerSample} bit, expected 48000 Hz/stereo/32-bit float.");
    }
    if (byteCount % format.BlockAlign != 0)
    {
        throw new InvalidOperationException($"Capture returned {byteCount} bytes, not an integral number of audio frames.");
    }
}

static SequenceMatch FindSequence(ReadOnlySpan<float> recorded, ReadOnlySpan<float> expected, int channels, double tolerance)
{
    const int prefixSamples = 256;
    var prefixLength = Math.Min(prefixSamples, expected.Length);
    var best = new SequenceMatch(false, 0, 0, double.PositiveInfinity);

    for (var offset = 0; offset + prefixLength <= recorded.Length; offset += channels)
    {
        var prefixMatches = true;
        for (var index = 0; index < prefixLength; index++)
        {
            if (Math.Abs(recorded[offset + index] - expected[index]) > tolerance)
            {
                prefixMatches = false;
                break;
            }
        }
        if (!prefixMatches)
        {
            continue;
        }

        var comparable = Math.Min(expected.Length, recorded.Length - offset);
        var matched = 0;
        var maximumError = 0d;
        for (; matched < comparable; matched++)
        {
            var error = Math.Abs(recorded[offset + matched] - expected[matched]);
            maximumError = Math.Max(maximumError, error);
            if (error > tolerance)
            {
                break;
            }
        }

        if (matched > best.MatchedSamples)
        {
            best = new SequenceMatch(matched == expected.Length, offset, matched, maximumError);
        }
        if (matched == expected.Length)
        {
            return new SequenceMatch(true, offset, matched, maximumError);
        }
    }

    return best;
}

internal sealed record SequenceMatch(bool Success, int OffsetSamples, int MatchedSamples, double MaximumAbsoluteError);

internal sealed class FiniteWaveProvider(WaveFormat waveFormat, byte[] data) : IWaveProvider
{
    private int offset;

    public WaveFormat WaveFormat { get; } = waveFormat;

    public int Read(byte[] buffer, int bufferOffset, int count)
    {
        var remaining = data.Length - offset;
        var copied = Math.Min(count, remaining);
        if (copied <= 0)
        {
            return 0;
        }

        Buffer.BlockCopy(data, offset, buffer, bufferOffset, copied);
        offset += copied;
        return copied;
    }
}

internal sealed class SilenceWaveProvider(WaveFormat waveFormat) : IWaveProvider
{
    public WaveFormat WaveFormat { get; } = waveFormat;

    public int Read(byte[] buffer, int offset, int count)
    {
        Array.Clear(buffer, offset, count);
        return count;
    }
}

internal sealed class CaptureCollector(int maximumBytes)
{
    private readonly Lock gate = new();
    private readonly MemoryStream stream = new(capacity: maximumBytes);

    public long DroppedBytes { get; private set; }

    public void OnDataAvailable(ReadOnlySpan<byte> data, AudioClientBufferFlags _, long __, long ___)
    {
        lock (gate)
        {
            var available = maximumBytes - checked((int)stream.Length);
            var written = Math.Min(available, data.Length);
            if (written > 0)
            {
                stream.Write(data[..written]);
            }
            DroppedBytes += data.Length - written;
        }
    }

    public byte[] ToArray()
    {
        lock (gate)
        {
            return stream.ToArray();
        }
    }
}
