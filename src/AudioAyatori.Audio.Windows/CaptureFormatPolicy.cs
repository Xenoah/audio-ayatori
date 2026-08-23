using NAudio.Wave;

namespace AudioAyatori.Audio.Windows;

/// <summary>
/// Keeps mono/stereo endpoints in their native mix format for the lowest
/// available latency, while asking the Windows shared-mode engine to convert
/// wider endpoint formats before NAudio.Extras receives them.
/// </summary>
internal static class CaptureFormatPolicy
{
    public static WaveFormat? GetRequestedFormat(
        WaveFormat deviceMixFormat,
        AudioEngineSettings settings)
    {
        ArgumentNullException.ThrowIfNull(deviceMixFormat);
        ArgumentNullException.ThrowIfNull(settings);

        if (deviceMixFormat.Channels is 1 or 2)
        {
            return null;
        }

        return WaveFormat.CreateIeeeFloatWaveFormat(
            settings.MixSampleRate,
            settings.MixChannels);
    }
}
