namespace AudioAyatori.DriverClient;

public interface IPortControlClient
{
    Task<VirtualCableInfo> CreateCableAsync(
        string name,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VirtualCableInfo>> ListCablesAsync(
        CancellationToken cancellationToken = default);

    Task RemoveCableAsync(Guid portId, CancellationToken cancellationToken = default);
}
