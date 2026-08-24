using System.ComponentModel;
using AudioAyatori.DriverClient;
using Microsoft.Extensions.Logging;

namespace AudioAyatori.Service;

public sealed class CableControlService
{
    private const int ErrorBusy = 170;
    private const int ErrorAccessDenied = 5;
    private const int ErrorDeviceNotConnected = 1167;
    private const int ErrorDeviceInUse = 2404;
    private const int ErrorNotFound = 1168;

    private readonly IVirtualCableDriverClient _driver;
    private readonly ICableConfigurationStore _store;
    private readonly ILogger<CableControlService> _logger;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public CableControlService(
        IVirtualCableDriverClient driver,
        ICableConfigurationStore store,
        ILogger<CableControlService> logger)
    {
        _driver = driver;
        _store = store;
        _logger = logger;
    }

    public async Task RestoreDesiredCablesAsync(CancellationToken cancellationToken)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var desired = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var actual = await _driver.ListCablesAsync(cancellationToken).ConfigureAwait(false);
            var actualIds = actual.Select(cable => cable.PortId).ToHashSet();

            foreach (var cable in desired.Where(cable => !actualIds.Contains(cable.PortId)))
            {
                await _driver.CreateCableAsync(cable, cancellationToken).ConfigureAwait(false);
                _logger.LogInformation(
                    "Restored virtual cable {CableId} ({CableName}).",
                    cable.PortId,
                    cable.Name);
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<PortControlResponse> ExecuteAsync(
        PortControlRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validationError = Validate(request);
        if (validationError is not null)
        {
            return validationError;
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return request.Operation switch
            {
                "create" => await CreateAsync(request, cancellationToken).ConfigureAwait(false),
                "list" => await ListAsync(request, cancellationToken).ConfigureAwait(false),
                "remove" => await RemoveAsync(request, cancellationToken).ConfigureAwait(false),
                _ => PortControlResponse.Failure(
                    request.RequestId,
                    "unsupported_operation",
                    "operation must be create, list, or remove."),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Virtual-cable operation {Operation} ({RequestId}) failed.",
                request.Operation,
                request.RequestId);
            return MapFailure(request.RequestId, exception);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<PortControlResponse> CreateAsync(
        PortControlRequest request,
        CancellationToken cancellationToken)
    {
        var desired = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        var actual = await _driver.ListCablesAsync(cancellationToken).ConfigureAwait(false);
        if (desired.Count >= DriverIoctl.MaximumCableCount ||
            actual.Count >= DriverIoctl.MaximumCableCount)
        {
            return PortControlResponse.Failure(
                request.RequestId,
                "cable_limit",
                $"仮想ケーブルは最大{DriverIoctl.MaximumCableCount}本です。");
        }

        var cable = new VirtualCableDefinition(
            Guid.NewGuid(),
            request.Name!.Trim(),
            request.SampleRate!.Value,
            request.Channels!.Value);
        var created = await _driver.CreateCableAsync(cable, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await _store.SaveAsync(desired.Append(cable).ToArray(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await _driver.RemoveCableAsync(cable.PortId, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception rollbackException)
            {
                _logger.LogError(
                    rollbackException,
                    "Could not roll back cable {CableId} after persistence failed.",
                    cable.PortId);
            }

            throw;
        }

        return PortControlResponse.Success(
            request.RequestId,
            [created],
            "仮想ケーブルを追加しました。");
    }

    private async Task<PortControlResponse> ListAsync(
        PortControlRequest request,
        CancellationToken cancellationToken)
    {
        var cables = await _driver.ListCablesAsync(cancellationToken).ConfigureAwait(false);
        return PortControlResponse.Success(request.RequestId, cables);
    }

    private async Task<PortControlResponse> RemoveAsync(
        PortControlRequest request,
        CancellationToken cancellationToken)
    {
        var desired = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        await _driver.RemoveCableAsync(request.PortId!.Value, cancellationToken)
            .ConfigureAwait(false);
        await _store.SaveAsync(
                desired.Where(cable => cable.PortId != request.PortId.Value).ToArray(),
                cancellationToken)
            .ConfigureAwait(false);
        return PortControlResponse.Success(
            request.RequestId,
            message: "仮想ケーブルを削除しました。");
    }

    private static PortControlResponse? Validate(PortControlRequest request)
    {
        if (request.RequestId == Guid.Empty)
        {
            return PortControlResponse.Failure(
                request.RequestId,
                "invalid_request_id",
                "requestId must be a non-empty UUID.");
        }

        if (request.UnrecognizedProperties is { Count: > 0 })
        {
            return PortControlResponse.Failure(
                request.RequestId,
                "unknown_property",
                "The request contains an unknown property.");
        }

        return request.Operation switch
        {
            "create" when request.PortId is not null => InvalidShape(request),
            "create" when string.IsNullOrWhiteSpace(request.Name) ||
                          request.Name.Length > DriverIoctl.MaximumNameCharacters ||
                          request.Name.Any(char.IsControl) => PortControlResponse.Failure(
                request.RequestId,
                "invalid_name",
                $"name must contain 1 to {DriverIoctl.MaximumNameCharacters} characters."),
            "create" when request.SampleRate != 48_000 || request.Channels != 2 =>
                PortControlResponse.Failure(
                    request.RequestId,
                    "unsupported_format",
                    "The first driver implementation supports only 48000 Hz stereo."),
            "create" => null,
            "list" when request.Name is not null || request.SampleRate is not null ||
                        request.Channels is not null || request.PortId is not null => InvalidShape(request),
            "list" => null,
            "remove" when request.PortId is null || request.PortId == Guid.Empty ||
                          request.Name is not null || request.SampleRate is not null ||
                          request.Channels is not null => InvalidShape(request),
            "remove" => null,
            _ => PortControlResponse.Failure(
                request.RequestId,
                "unsupported_operation",
                "operation must be create, list, or remove."),
        };
    }

    private static PortControlResponse InvalidShape(PortControlRequest request) =>
        PortControlResponse.Failure(
            request.RequestId,
            "invalid_request",
            $"The {request.Operation} request does not match its schema.");

    private static PortControlResponse MapFailure(Guid requestId, Exception exception)
    {
        return exception switch
        {
            Win32Exception { NativeErrorCode: ErrorBusy or ErrorDeviceInUse } =>
                PortControlResponse.Failure(
                    requestId,
                    "device_busy",
                    "ケーブルが使用中です。使用しているアプリとAudio Ayatoriのルーティングを停止してください。"),
            FileNotFoundException => PortControlResponse.Failure(
                requestId,
                "driver_unavailable",
                "Audio Ayatori仮想ケーブルドライバーが見つかりません。"),
            Win32Exception { NativeErrorCode: ErrorDeviceNotConnected } =>
                PortControlResponse.Failure(
                    requestId,
                    "driver_unavailable",
                    "Audio Ayatori仮想ケーブルドライバーへ接続できません。"),
            Win32Exception { NativeErrorCode: ErrorNotFound } =>
                PortControlResponse.Failure(
                    requestId,
                    "port_not_found",
                    "指定された仮想ケーブルは存在しません。"),
            Win32Exception { NativeErrorCode: ErrorAccessDenied } =>
                PortControlResponse.Failure(
                    requestId,
                    "access_denied",
                    "仮想ケーブルドライバーへのアクセスが拒否されました。"),
            UnauthorizedAccessException => PortControlResponse.Failure(
                requestId,
                "access_denied",
                "ドライバーまたは保存先へのアクセスが拒否されました。"),
            NotSupportedException => PortControlResponse.Failure(
                requestId,
                "unsupported_format",
                exception.Message),
            InvalidDataException => PortControlResponse.Failure(
                requestId,
                "invalid_state",
                "仮想ケーブルの保存データまたはドライバー応答が不正です。"),
            _ => PortControlResponse.Failure(
                requestId,
                "operation_failed",
                "仮想ケーブル操作に失敗しました。サービスのイベントログを確認してください。"),
        };
    }
}
