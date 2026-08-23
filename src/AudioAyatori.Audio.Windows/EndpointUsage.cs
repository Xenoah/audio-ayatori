namespace AudioAyatori.Audio.Windows;

[Flags]
public enum EndpointUsage
{
    None = 0,
    Capture = 1 << 0,
    Loopback = 1 << 1,
    Render = 1 << 2,
}
