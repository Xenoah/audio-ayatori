using System.ComponentModel;
using AudioAyatori.DriverClient;
using Microsoft.Extensions.Logging.Abstractions;

namespace AudioAyatori.Service.Tests;

public sealed class CableControlServiceTests
{
    [Fact]
    public async Task FileStoreRoundTripsVersionedDesiredState()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "AudioAyatori.Service.Tests",
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "virtual-cables.json");
        try
        {
            var expected = new VirtualCableDefinition(Guid.NewGuid(), "Persisted Cable");
            var store = new FileCableConfigurationStore(path);

            await store.SaveAsync([expected]);
            var loaded = await store.LoadAsync();

            Assert.Equal(expected, Assert.Single(loaded));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CreateAddsDriverCableAndPersistsDesiredState()
    {
        var driver = new FakeDriver();
        var store = new MemoryStore();
        var service = CreateService(driver, store);

        var response = await service.ExecuteAsync(
            PortControlRequest.Create("Test Cable"),
            CancellationToken.None);

        Assert.True(response.Ok);
        var cable = Assert.Single(response.Ports);
        Assert.Equal("Test Cable", cable.Name);
        Assert.Equal(cable.PortId, Assert.Single(store.Cables).PortId);
        Assert.Equal(cable.PortId, Assert.Single(driver.Cables).PortId);
    }

    [Fact]
    public async Task UnsupportedCreateFormatIsRejectedBeforeDriverCall()
    {
        var driver = new FakeDriver();
        var store = new MemoryStore();
        var service = CreateService(driver, store);
        var request = new PortControlRequest
        {
            RequestId = Guid.NewGuid(),
            Operation = "create",
            Name = "Wrong format",
            SampleRate = 44_100,
            Channels = 2,
        };

        var response = await service.ExecuteAsync(request, CancellationToken.None);

        Assert.False(response.Ok);
        Assert.Equal("unsupported_format", response.ErrorCode);
        Assert.Empty(driver.Cables);
        Assert.Empty(store.Cables);
    }

    [Fact]
    public async Task ControlCharactersInCableNameAreRejected()
    {
        var driver = new FakeDriver();
        var store = new MemoryStore();
        var service = CreateService(driver, store);

        var response = await service.ExecuteAsync(
            PortControlRequest.Create("Line one\nLine two"),
            CancellationToken.None);

        Assert.False(response.Ok);
        Assert.Equal("invalid_name", response.ErrorCode);
        Assert.Empty(driver.Cables);
        Assert.Empty(store.Cables);
    }

    [Fact]
    public async Task BusyRemoveKeepsDesiredState()
    {
        var id = Guid.NewGuid();
        var definition = new VirtualCableDefinition(id, "Busy Cable");
        var driver = new FakeDriver([definition]) { RemoveError = new Win32Exception(170) };
        var store = new MemoryStore([definition]);
        var service = CreateService(driver, store);

        var response = await service.ExecuteAsync(
            PortControlRequest.Remove(id),
            CancellationToken.None);

        Assert.False(response.Ok);
        Assert.Equal("device_busy", response.ErrorCode);
        Assert.Equal(id, Assert.Single(store.Cables).PortId);
        Assert.Equal(id, Assert.Single(driver.Cables).PortId);
    }

    [Fact]
    public async Task StartupRestoresOnlyMissingDesiredCables()
    {
        var existing = new VirtualCableDefinition(Guid.NewGuid(), "Existing");
        var missing = new VirtualCableDefinition(Guid.NewGuid(), "Missing");
        var unmanaged = new VirtualCableDefinition(Guid.NewGuid(), "Driver only");
        var driver = new FakeDriver([existing, unmanaged]);
        var store = new MemoryStore([existing, missing]);
        var service = CreateService(driver, store);

        await service.RestoreDesiredCablesAsync(CancellationToken.None);

        Assert.Equal(3, driver.Cables.Count);
        Assert.Contains(driver.Cables, cable => cable.PortId == missing.PortId);
        Assert.Contains(driver.Cables, cable => cable.PortId == unmanaged.PortId);
    }

    private static CableControlService CreateService(
        IVirtualCableDriverClient driver,
        ICableConfigurationStore store) =>
        new(driver, store, NullLogger<CableControlService>.Instance);

    private sealed class MemoryStore : ICableConfigurationStore
    {
        public MemoryStore(IEnumerable<VirtualCableDefinition>? initial = null)
        {
            Cables = initial?.ToList() ?? [];
        }

        public List<VirtualCableDefinition> Cables { get; private set; }

        public Task<IReadOnlyList<VirtualCableDefinition>> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<VirtualCableDefinition>>(Cables.ToArray());
        }

        public Task SaveAsync(
            IReadOnlyList<VirtualCableDefinition> cables,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Cables = cables.ToList();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDriver : IVirtualCableDriverClient
    {
        public FakeDriver(IEnumerable<VirtualCableDefinition>? initial = null)
        {
            Cables = initial?.Select(ToInfo).ToList() ?? [];
        }

        public List<VirtualCableInfo> Cables { get; }

        public Exception? RemoveError { get; init; }

        public Task<VirtualCableInfo> CreateCableAsync(
            VirtualCableDefinition cable,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = ToInfo(cable);
            Cables.Add(info);
            return Task.FromResult(info);
        }

        public Task<IReadOnlyList<VirtualCableInfo>> ListCablesAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<VirtualCableInfo>>(Cables.ToArray());
        }

        public Task RemoveCableAsync(
            Guid portId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RemoveError is not null)
            {
                throw RemoveError;
            }

            Cables.RemoveAll(cable => cable.PortId == portId);
            return Task.CompletedTask;
        }

        private static VirtualCableInfo ToInfo(VirtualCableDefinition cable) => new(
            cable.PortId,
            cable.Name,
            cable.SampleRate,
            cable.Channels,
            VirtualCableState.Ready,
            0,
            0);
    }
}
