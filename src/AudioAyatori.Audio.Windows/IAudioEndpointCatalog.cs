namespace AudioAyatori.Audio.Windows;

public interface IAudioEndpointCatalog
{
    IReadOnlyList<AudioEndpointDescriptor> GetActiveEndpoints();
}
