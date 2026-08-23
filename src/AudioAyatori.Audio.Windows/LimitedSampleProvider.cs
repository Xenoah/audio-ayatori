using NAudio.Wave;

namespace AudioAyatori.Audio.Windows;

internal sealed class LimitedSampleProvider(ISampleProvider source) : ISampleProvider
{
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<float> buffer)
    {
        var read = source.Read(buffer);
        var samples = buffer[..read];
        for (var index = 0; index < samples.Length; index++)
        {
            var value = samples[index];
            samples[index] = float.IsFinite(value)
                ? Math.Clamp(value, -1f, 1f)
                : 0f;
        }

        return read;
    }
}
