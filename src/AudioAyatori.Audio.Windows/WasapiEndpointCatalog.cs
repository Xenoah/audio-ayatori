using NAudio.CoreAudioApi;

namespace AudioAyatori.Audio.Windows;

public sealed class WasapiEndpointCatalog : IAudioEndpointCatalog
{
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
                // A malformed optional property on one third-party endpoint must not
                // make every other Windows endpoint disappear from the picker.
                var id = TryRead(() => device.ID);
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var friendlyName = TryRead(() => device.FriendlyName);
                var deviceName = TryRead(() => device.DeviceFriendlyName);
                var name = FirstNonBlank(friendlyName, deviceName, id);
                destination.Add(new AudioEndpointDescriptor(
                    id,
                    name,
                    endpointFlow,
                    defaultIds.Contains(id),
                    EndpointRoutingPolicy.IsVirtualEndpoint(friendlyName, deviceName)));
            }
        }
    }

    private static string? TryRead(Func<string> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return null;
        }
    }

    private static string FirstNonBlank(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        throw new ArgumentException("At least one endpoint label must be present.", nameof(values));
    }
}
