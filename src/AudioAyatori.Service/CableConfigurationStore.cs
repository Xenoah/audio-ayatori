using System.Text;
using System.Text.Json;
using AudioAyatori.DriverClient;

namespace AudioAyatori.Service;

public interface ICableConfigurationStore
{
    Task<IReadOnlyList<VirtualCableDefinition>> LoadAsync(
        CancellationToken cancellationToken = default);

    Task SaveAsync(
        IReadOnlyList<VirtualCableDefinition> cables,
        CancellationToken cancellationToken = default);
}

public sealed class FileCableConfigurationStore : ICableConfigurationStore
{
    private const int SchemaVersion = 1;
    private const long MaximumFileSize = 1024 * 1024;
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly bool _enforceSecureDirectory;

    public FileCableConfigurationStore(
        string path,
        bool enforceSecureDirectory = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A configuration path is required.", nameof(path));
        }

        _path = Path.GetFullPath(path);
        _enforceSecureDirectory = enforceSecureDirectory;
    }

    public async Task<IReadOnlyList<VirtualCableDefinition>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        EnsurePersistenceBoundary();
        if (!File.Exists(_path))
        {
            return [];
        }

        var file = new FileInfo(_path);
        if (file.Length > MaximumFileSize)
        {
            throw new InvalidDataException("The virtual-cable configuration is too large.");
        }

        var json = await File.ReadAllTextAsync(_path, cancellationToken)
            .ConfigureAwait(false);
        StoredConfiguration? stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredConfiguration>(json, SerializerOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The virtual-cable configuration is not valid JSON.",
                exception);
        }

        if (stored is null || stored.SchemaVersion != SchemaVersion || stored.Cables is null)
        {
            throw new InvalidDataException("The virtual-cable configuration schema is unsupported.");
        }

        Validate(stored.Cables);
        return stored.Cables.ToArray();
    }

    public async Task SaveAsync(
        IReadOnlyList<VirtualCableDefinition> cables,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cables);
        Validate(cables);

        var directory = EnsurePersistenceBoundary();

        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var stored = new StoredConfiguration(SchemaVersion, cables.ToArray());
            var json = JsonSerializer.Serialize(stored, SerializerOptions);
            await File.WriteAllTextAsync(
                    temporaryPath,
                    json,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private string EnsurePersistenceBoundary()
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw new InvalidOperationException("The configuration path has no parent directory.");
        if (_enforceSecureDirectory)
        {
            SecureStateDirectory.Ensure(directory);
            SecureStateDirectory.RejectReparsePointFile(_path);
        }
        else
        {
            Directory.CreateDirectory(directory);
        }

        return directory;
    }

    private static void Validate(IReadOnlyList<VirtualCableDefinition> cables)
    {
        if (cables.Count > DriverIoctl.MaximumCableCount)
        {
            throw new InvalidDataException("The virtual-cable configuration exceeds the driver limit.");
        }

        var ids = new HashSet<Guid>();
        foreach (var cable in cables)
        {
            if (cable.PortId == Guid.Empty || !ids.Add(cable.PortId))
            {
                throw new InvalidDataException("The virtual-cable configuration has an invalid or duplicate ID.");
            }

            if (string.IsNullOrWhiteSpace(cable.Name) ||
                cable.Name.Length > DriverIoctl.MaximumNameCharacters ||
                cable.Name.Any(char.IsControl) ||
                cable.SampleRate != 48_000 ||
                cable.Channels != 2)
            {
                throw new InvalidDataException("The virtual-cable configuration contains an unsupported cable.");
            }
        }
    }

    private sealed record StoredConfiguration(
        int SchemaVersion,
        VirtualCableDefinition[] Cables);
}
