using NAudio.Extras;
using NAudio.Wave;

namespace AudioAyatori.Audio.Windows;

/// <summary>
/// Adapts RealtimeCaptureMixer's wall-clock-paced, array-based reads to the
/// continuous ISampleProvider contract expected by a live WASAPI player.
/// </summary>
internal sealed class ContinuousRealtimeSampleProvider(
    RealtimeCaptureMixer source) : ISampleProvider
{
    private float[] _readBuffer = [];

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<float> destination)
    {
        if (destination.IsEmpty)
        {
            return 0;
        }

        if (_readBuffer.Length < destination.Length)
        {
            _readBuffer = new float[destination.Length];
        }

        var read = source.Read(_readBuffer, 0, destination.Length);
        if ((uint)read > (uint)destination.Length)
        {
            throw new InvalidOperationException(
                "The realtime mixer returned an invalid sample count.");
        }

        _readBuffer.AsSpan(0, read).CopyTo(destination);
        destination[read..].Clear();

        // A live render stream must not signal end-of-stream merely because the
        // capture clock has not produced the next packet yet. Silence fills gaps.
        return destination.Length;
    }
}
