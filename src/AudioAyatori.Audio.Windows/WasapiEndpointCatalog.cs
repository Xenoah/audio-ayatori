using NAudio.CoreAudioApi;

namespace AudioAyatori.Audio.Windows;

public sealed class WasapiEndpointCatalog : IAudioEndpointCatalog
{
    private static readonly string[] VirtualMarkers =
    [
        "virtual",
        "vb-audio",
        "cable input",
        "cable output",
        "voicemeeter",
        "audio ayatori",
        "audio-ayatori",
    ];

    public IReadOnlyList<AudioEndpointDescriptor> GetActiveEndpoints()
    {
        using var enumerator = new MMDeviceEnumerator();
        var defaults = GetDefaultIds(enumerator);
        var result = new List<AudioEndpointDescriptor>();

        AddFlow(enumerator, DataFlow.Capture, EndpointFlow.Capture, defaults, result);
        AddFlow(enumerator, DataFlow.Render, EndpointFlow.Render, defaults, result);

        return result
            .OrderBy(endpoint => endpoint.Flow)
            .ThenByDescending(endpoint => endpoint.IsDefault)
            .ThenBy(endpoint => endpoint.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static HashSet<string> GetDefaultIds(MMDeviceEnumerator enumerator)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var flow in new[] { DataFlow.Capture, DataFlow.Render })
        {
            foreach (var role in new[] { Role.Console, Role.Multimedia, Role.Communications })
            {
                try
                {
                    using var device = enumerator.GetDefaultAudioEndpoint(flow, role);
                    ids.Add(device.ID);
                }
                catch
                {
                    // A machine is allowed to have no active default for a flow/role.
                }
            }
        }

        return ids;
    }

    private static void AddFlow(
        MMDeviceEnumerator enumerator,
        DataFlow dataFlow,
        EndpointFlow endpointFlow,
        IReadOnlySet<string> defaultIds,
        ICollection<AudioEndpointDescriptor> destination)
    {
        using var devices = enumerator.EnumerateAudioEndPoints(dataFlow, DeviceState.Active);
        foreach (var device in devices)
        {
            using (device)
            {
                var name = device.FriendlyName;
                destination.Add(new AudioEndpointDescriptor(
                    device.ID,
                    name,
                    endpointFlow,
                    defaultIds.Contains(device.ID),
                    VirtualMarkers.Any(marker =>
                        name.Contains(marker, StringComparison.OrdinalIgnoreCase))));
            }
        }
    }
}
