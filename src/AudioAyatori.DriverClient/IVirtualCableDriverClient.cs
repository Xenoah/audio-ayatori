namespace AudioAyatori.DriverClient;

public interface IVirtualCableDriverClient
{
    Task<VirtualCableInfo> CreateCableAsync(
        VirtualCableDefinition cable,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VirtualCableInfo>> ListCablesAsync(
        CancellationToken cancellationToken = default);

    Task RemoveCableAsync(Guid portId, CancellationToken cancellationToken = default);
}
