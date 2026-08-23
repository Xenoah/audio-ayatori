namespace AudioAyatori.Audio.Windows;

public sealed record AudioEndpointDescriptor(
    string Id,
    string Name,
    EndpointFlow Flow,
    bool IsDefault,
    bool IsVirtual);
