using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using AudioAyatori.DriverClient;
using Microsoft.Win32.SafeHandles;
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
        throw new ArgumentException(
            "Command is required: list, loopback, hold, driver-list, driver-remove, or security.");
    }

    var command = args[0].ToLowerInvariant();
    var options = ParseOptions(args.Skip(1));
    object result = command switch
    {
        "list" => ListEndpoints(),
        "loopback" => await RunLoopbackAsync(options),
        "hold" => await HoldEndpointsAsync(options),
        "driver-list" => await ListDriverCablesAsync(),
        "driver-remove" => await RemoveDriverCableAsync(options),
        "security" => RunRestrictedSecurityProbe(options),
        _ => throw new ArgumentException(
            $"Unknown command '{command}'. Expected list, loopback, hold, driver-list, driver-remove, or security."),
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

static async Task<IReadOnlyList<VirtualCableInfo>> ListDriverCablesAsync()
{
    var driver = new WindowsVirtualCableDriverClient();
    return await driver.ListCablesAsync();
}

static async Task<object> RemoveDriverCableAsync(IReadOnlyDictionary<string, string> options)
{
    var idText = GetRequiredOption(options, "port-id");
    if (!Guid.TryParse(idText, out var portId) || portId == Guid.Empty)
    {
        throw new ArgumentException("--port-id must be a non-empty UUID.");
    }

    var driver = new WindowsVirtualCableDriverClient();
    await driver.RemoveCableAsync(portId);
    return new { ok = true, portId };
}

static object RunRestrictedSecurityProbe(IReadOnlyDictionary<string, string> options)
{
    var pipeName = options.TryGetValue("pipe", out var configuredPipeName)
        ? configuredPipeName
        : PortControlProtocol.PipeName;
    if (string.IsNullOrWhiteSpace(pipeName))
    {
        throw new ArgumentException("--pipe cannot be empty.");
    }

    using var identity = WindowsIdentity.GetCurrent(
        TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
    if (identity.IsSystem)
    {
        throw new InvalidOperationException(
            "Run the security probe from an elevated interactive user, not LocalSystem.");
    }

    var principal = new WindowsPrincipal(identity);
    if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
    {
        throw new InvalidOperationException(
            "Run the security probe from an elevated administrator process.");
    }

    var interactiveSid = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
    if (identity.Groups is null || !identity.Groups.Contains(interactiveSid))
    {
        throw new InvalidOperationException(
            "The current token is not interactive; the pipe access check would not represent the WPF user.");
    }

    using var restrictedToken = CreateRestrictedTokenWithoutAdministrators(identity.AccessToken);
    var pipePorts = WindowsIdentity.RunImpersonated(
        restrictedToken,
        () => ListServiceCablesSynchronously(pipeName));
    var directDriverError = WindowsIdentity.RunImpersonated(
        restrictedToken,
        () =>
        {
            try
            {
                var driver = new WindowsVirtualCableDriverClient();
                _ = driver.ListCablesAsync().GetAwaiter().GetResult();
                return 0;
            }
            catch (Win32Exception exception)
            {
                return exception.NativeErrorCode;
            }
        });

    const int ErrorAccessDenied = 5;
    if (directDriverError != ErrorAccessDenied)
    {
        throw new InvalidOperationException(
            directDriverError == 0
                ? "A non-admin restricted token opened the driver control interface."
                : $"Direct driver access failed with Win32 error {directDriverError}, expected ACCESS_DENIED (5).");
    }

    return new
    {
        ok = true,
        user = identity.Name,
        pipePortCount = pipePorts.Count,
        directDriverError,
    };
}

static IReadOnlyList<VirtualCableInfo> ListServiceCablesSynchronously(string pipeName)
{
    using var pipe = new NamedPipeClientStream(
        ".",
        pipeName,
        PipeDirection.InOut,
        PipeOptions.None);
    pipe.Connect(timeout: 5_000);
    var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    using var reader = new StreamReader(pipe, utf8, false, 1024, leaveOpen: true);
    using var writer = new StreamWriter(pipe, utf8, 1024, leaveOpen: true)
    {
        AutoFlush = true,
        NewLine = "\n",
    };

    var request = PortControlRequest.List();
    writer.WriteLine(PortControlProtocol.SerializeRequest(request));
    var responseLine = reader.ReadLineAsync()
        .WaitAsync(TimeSpan.FromSeconds(10))
        .GetAwaiter()
        .GetResult()
        ?? throw new InvalidDataException("The service closed the pipe without a response.");
    var response = PortControlProtocol.DeserializeResponse(responseLine);
    if (response.RequestId != request.RequestId || !response.Ok)
    {
        throw new InvalidDataException(
            response.Message ?? "The restricted pipe LIST request failed.");
    }

    return response.Ports;
}

static SafeAccessTokenHandle CreateRestrictedTokenWithoutAdministrators(
    SafeAccessTokenHandle existingToken)
{
    var administrators = new SecurityIdentifier(
        WellKnownSidType.BuiltinAdministratorsSid,
        null);
    var sidBytes = new byte[administrators.BinaryLength];
    administrators.GetBinaryForm(sidBytes, 0);
    var sidBuffer = Marshal.AllocHGlobal(sidBytes.Length);
    try
    {
        Marshal.Copy(sidBytes, 0, sidBuffer, sidBytes.Length);
        var disabledSids = new[]
        {
            new NativeMethods.SidAndAttributes
            {
                Sid = sidBuffer,
                Attributes = 0,
            },
        };
        if (!NativeMethods.CreateRestrictedToken(
                existingToken,
                NativeMethods.DisableMaxPrivilege,
                checked((uint)disabledSids.Length),
                disabledSids,
                0,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                out var restrictedToken))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return restrictedToken;
    }
    finally
    {
        Marshal.FreeHGlobal(sidBuffer);
    }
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
    SetUnityEndpointVolume(renderDevice);
    SetUnityEndpointVolume(captureDevice);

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
    var recordingStopped = new TaskCompletionSource<Exception?>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    recorder.RecordingStopped += (_, eventArgs) =>
        recordingStopped.TrySetResult(eventArgs.Exception);
    recorder.DataAvailable += collector.OnDataAvailable;

    await using var player = new WasapiPlayerBuilder()
        .WithDevice(renderDevice)
        .WithSharedMode()
        .WithEventSync()
        .WithLatency(20)
        .Build();
    var playbackStopped = new TaskCompletionSource<Exception?>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    player.PlaybackStopped += (_, eventArgs) =>
        playbackStopped.TrySetResult(eventArgs.Exception);
    player.Init(new FiniteWaveProvider(format, expectedBytes));

    recorder.StartRecording();
    await Task.Delay(settleMilliseconds);
    player.Play();
    var playbackMilliseconds = (int)Math.Ceiling(frames * 1_000d / SampleRate);
    await Task.Delay(playbackMilliseconds + 750);
    player.Stop();
    var playbackException = await playbackStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (playbackException is not null)
    {
        throw new InvalidOperationException("WASAPI playback failed.", playbackException);
    }
    recorder.StopRecording();
    var recordingException = await recordingStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (recordingException is not null)
    {
        throw new InvalidOperationException("WASAPI capture failed.", recordingException);
    }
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
    SetUnityEndpointVolume(renderDevice);
    SetUnityEndpointVolume(captureDevice);
    var format = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);
    var collector = new CaptureCollector(maximumBytes: SampleRate * format.BlockAlign);

    await using var recorder = new WasapiRecorderBuilder()
        .WithDevice(captureDevice)
        .WithSharedMode()
        .WithFormat(format)
        .WithEventSync()
        .WithBufferLength(20)
        .Build();
    var recordingStopped = new TaskCompletionSource<Exception?>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    recorder.RecordingStopped += (_, eventArgs) =>
        recordingStopped.TrySetResult(eventArgs.Exception);
    recorder.DataAvailable += collector.OnDataAvailable;

    await using var player = new WasapiPlayerBuilder()
        .WithDevice(renderDevice)
        .WithSharedMode()
        .WithEventSync()
        .WithLatency(20)
        .Build();
    var playbackStopped = new TaskCompletionSource<Exception?>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    player.PlaybackStopped += (_, eventArgs) =>
        playbackStopped.TrySetResult(eventArgs.Exception);
    player.Init(new SilenceWaveProvider(format));

    recorder.StartRecording();
    player.Play();
    var fullReadyPath = Path.GetFullPath(readyFile);
    Directory.CreateDirectory(Path.GetDirectoryName(fullReadyPath)!);
    await File.WriteAllTextAsync(fullReadyPath, "ready");
    await Task.Delay(TimeSpan.FromSeconds(seconds));
    player.Stop();
    var playbackException = await playbackStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (playbackException is not null)
    {
        throw new InvalidOperationException("WASAPI endpoint hold playback failed.", playbackException);
    }
    recorder.StopRecording();
    var recordingException = await recordingStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (recordingException is not null)
    {
        throw new InvalidOperationException("WASAPI endpoint hold capture failed.", recordingException);
    }
    recorder.DataAvailable -= collector.OnDataAvailable;

    return new
    {
        ok = true,
        heldSeconds = seconds,
        renderId = renderDevice.ID,
        captureId = captureDevice.ID,
    };
}

static void SetUnityEndpointVolume(MMDevice device)
{
    device.AudioEndpointVolume.Mute = false;
    device.AudioEndpointVolume.MasterVolumeLevelScalar = 1f;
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

    public int Read(Span<byte> buffer)
    {
        var remaining = data.Length - offset;
        var copied = Math.Min(buffer.Length, remaining);
        if (copied <= 0)
        {
            return 0;
        }

        data.AsSpan(offset, copied).CopyTo(buffer);
        offset += copied;
        return copied;
    }
}

internal sealed class SilenceWaveProvider(WaveFormat waveFormat) : IWaveProvider
{
    public WaveFormat WaveFormat { get; } = waveFormat;

    public int Read(Span<byte> buffer)
    {
        buffer.Clear();
        return buffer.Length;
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

internal static class NativeMethods
{
    internal const uint DisableMaxPrivilege = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SidAndAttributes
    {
        internal IntPtr Sid;
        internal uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateRestrictedToken(
        SafeAccessTokenHandle existingTokenHandle,
        uint flags,
        uint disableSidCount,
        [In] SidAndAttributes[] sidsToDisable,
        uint deletePrivilegeCount,
        IntPtr privilegesToDelete,
        uint restrictedSidCount,
        IntPtr sidsToRestrict,
        out SafeAccessTokenHandle newTokenHandle);
}
