using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using AudioAyatori.Audio.Windows;
using AudioAyatori.Core.Models;
using AudioAyatori.Core.Serialization;
using AudioAyatori.Core.Validation;
using AudioAyatori.DriverClient;

namespace AudioAyatori.App;

public partial class MainWindow : Window
{
    private readonly IAudioEndpointCatalog _endpointCatalog = new WasapiEndpointCatalog();
    private readonly IAudioRoutingEngine _audioEngine = new WasapiRoutingEngine();
    private readonly IPortControlClient _portControlClient = new NamedPipePortControlClient();
    private readonly GraphValidator _validator = new();
    private AudioProfile _profile = AudioProfile.Create("New profile");
    private Guid? _selectedNodeId;
    private Guid? _selectedConnectionId;
    private bool _updatingInspector;
    private bool _closeInProgress;
    private bool _allowClose;
    private bool _virtualCableBusy;

    public MainWindow()
    {
        InitializeComponent();
        AppVersionText.Text = $"Windows audio patchbay · v{GetProductVersion()}";

        GraphEditor.NodeSelected += SelectNode;
        GraphEditor.ConnectionSelected += SelectConnection;
        GraphEditor.SelectionCleared += ClearSelection;
        GraphEditor.ConnectionRequested += AddConnection;
        GraphEditor.NodeMoved += MoveNode;
        GraphEditor.DeleteSelectionRequested += DeleteCurrentSelection;
        _audioEngine.SnapshotChanged += AudioEngine_SnapshotChanged;

        SetProfile(_profile);
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshEndpoints();
        SetVirtualCableBusy(isBusy: true, message: "仮想ケーブル一覧を取得しています…");
        try
        {
            await RefreshVirtualCablesAsync(showErrorDialog: false);
        }
        finally
        {
            SetVirtualCableBusy(isBusy: false);
        }
    }

    private static string GetProductVersion()
    {
        var informationalVersion = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        return informationalVersion?.Split('+', 2)[0] ?? "unknown";
    }

    private void RefreshEndpoints_Click(object sender, RoutedEventArgs e) =>
        RefreshEndpoints();

    private async void CreateVirtualCable_Click(object sender, RoutedEventArgs e)
    {
        var name = VirtualCableNameBox.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(
                this,
                "仮想ケーブル名を入力してください。",
                "名前が必要です",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        SetVirtualCableBusy(isBusy: true, message: "仮想ケーブルを追加しています…");
        try
        {
            var endpointCountBefore = TryCountAudioAyatoriEndpoints();
            var created = await _portControlClient.CreateCableAsync(name);
            await RefreshVirtualCablesAsync(showErrorDialog: false);
            if (endpointCountBefore is int countBefore)
            {
                await WaitForEndpointCountAsync(
                    count => count >= countBefore + 2,
                    TimeSpan.FromSeconds(5));
            }
            RefreshEndpoints();
            VirtualCableNameBox.Text = NextVirtualCableName();
            SetStatus($"仮想ケーブル「{created.Name}」を追加しました。");
        }
        catch (Exception exception)
        {
            ShowVirtualCableError(exception, "仮想ケーブルを追加できません");
        }
        finally
        {
            SetVirtualCableBusy(isBusy: false);
        }
    }

    private async void RemoveVirtualCable_Click(object sender, RoutedEventArgs e)
    {
        if (VirtualCableList.SelectedItem is not VirtualCableInfo selected)
        {
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"「{selected.Name}」を削除しますか？\n使用中の場合はドライバーが削除を拒否します。",
            "仮想ケーブルを削除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        SetVirtualCableBusy(isBusy: true, message: "仮想ケーブルを削除しています…");
        try
        {
            var endpointCountBefore = TryCountAudioAyatoriEndpoints();
            await _portControlClient.RemoveCableAsync(selected.PortId);
            await RefreshVirtualCablesAsync(showErrorDialog: false);
            if (endpointCountBefore is int countBefore)
            {
                await WaitForEndpointCountAsync(
                    count => count <= Math.Max(0, countBefore - 2),
                    TimeSpan.FromSeconds(5));
            }
            RefreshEndpoints();
            SetStatus($"仮想ケーブル「{selected.Name}」を削除しました。");
        }
        catch (Exception exception)
        {
            ShowVirtualCableError(exception, "仮想ケーブルを削除できません");
        }
        finally
        {
            SetVirtualCableBusy(isBusy: false);
        }
    }

    private async void RefreshVirtualCables_Click(object sender, RoutedEventArgs e)
    {
        SetVirtualCableBusy(isBusy: true, message: "仮想ケーブル一覧を更新しています…");
        try
        {
            await RefreshVirtualCablesAsync(showErrorDialog: true);
            RefreshEndpoints();
        }
        finally
        {
            SetVirtualCableBusy(isBusy: false);
        }
    }

    private void VirtualCableList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveVirtualCableButton.IsEnabled =
            !_virtualCableBusy && VirtualCableList.SelectedItem is VirtualCableInfo;

    private void AddCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetSelectedEndpoint(NodeKind.Capture, out var endpoint))
        {
            return;
        }

        AddEndpointNode(endpoint, NodeKind.Capture);
    }

    private void AddLoopback_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetSelectedEndpoint(NodeKind.Loopback, out var endpoint))
        {
            return;
        }

        AddEndpointNode(endpoint, NodeKind.Loopback);
    }

    private void AddRender_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetSelectedEndpoint(NodeKind.Render, out var endpoint))
        {
            return;
        }

        AddEndpointNode(endpoint, NodeKind.Render);
    }

    private void AddMixer_Click(object sender, RoutedEventArgs e)
    {
        var mixerIndex = _profile.Nodes.Count(node => node.Kind == NodeKind.Mixer) + 1;
        var node = new AudioNode(
            Guid.NewGuid(),
            $"Mixer {mixerIndex}",
            NodeKind.Mixer,
            X: 405d,
            Y: NextY(NodeKind.Mixer));
        AddNode(node);
    }

    private void AddExistingVirtualDevice_Click(object sender, RoutedEventArgs e)
    {
        if (EndpointList.SelectedItem is not AudioEndpointDescriptor endpoint)
        {
            MessageBox.Show(
                this,
                "左の一覧から既存の仮想オーディオデバイスを選択してください。",
                "仮想デバイスの選択が必要です",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!endpoint.IsVirtual)
        {
            MessageBox.Show(
                this,
                $"「{endpoint.Name}」は仮想デバイスとして認識されていません。\n\n" +
                "通常のデバイスは上の録音入力／再生音ループバック／出力ボタンから追加してください。",
                "既存の仮想デバイスを選択してください",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var kind = endpoint.Flow == EndpointFlow.Capture
            ? NodeKind.Capture
            : NodeKind.Render;
        AddEndpointNode(endpoint, kind);
        SetStatus($"既存の仮想デバイス「{endpoint.Name}」を{kind}として追加しました。");
    }

    private async void StartEngine_Click(object sender, RoutedEventArgs e)
    {
        var validation = _validator.Validate(_profile);
        var error = validation.Errors.FirstOrDefault();
        if (error is not null)
        {
            MessageBox.Show(this, error.Message, "グラフを開始できません", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetEngineButtons(isBusy: true, isRunning: false);
        SetStatus("WASAPIエンドポイントを初期化しています…");
        try
        {
            var settings = new AudioEngineSettings
            {
                TryLowLatency = LowLatencyCheckBox.IsChecked == true,
                LimitOutput = LimiterCheckBox.IsChecked == true,
            };
            await _audioEngine.StartAsync(_profile, settings);
            ApplySnapshot(_audioEngine.Snapshot);
            SetStatus("ルーティングを開始しました。実測遅延は物理ループバックで確認してください。");
        }
        catch (Exception exception)
        {
            ApplySnapshot(_audioEngine.Snapshot);
            MessageBox.Show(this, exception.Message, "音声エンジンの開始に失敗", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetEngineButtons(isBusy: false, isRunning: _audioEngine.Snapshot.IsRunning);
        }
    }

    private async void StopEngine_Click(object sender, RoutedEventArgs e)
    {
        SetEngineButtons(isBusy: true, isRunning: true);
        try
        {
            await _audioEngine.StopAsync();
            ApplySnapshot(_audioEngine.Snapshot);
            SetStatus("ルーティングを停止しました。");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "音声エンジンの停止に失敗", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetEngineButtons(isBusy: false, isRunning: _audioEngine.Snapshot.IsRunning);
        }
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Audio Ayatoriプロファイルを保存",
            Filter = "Audio Ayatori profile (*.audio-ayatori.json)|*.audio-ayatori.json|JSON (*.json)|*.json",
            FileName = SafeFileName(_profile.Name) + ".audio-ayatori.json",
            AddExtension = true,
            DefaultExt = ".audio-ayatori.json",
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, AudioProfileJson.Serialize(_profile));
            SetStatus($"保存しました: {dialog.FileName}");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "保存できません", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_audioEngine.Snapshot.IsRunning)
        {
            MessageBox.Show(this, "ルーティングを停止してからプロファイルを開いてください。", "実行中", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Audio Ayatoriプロファイルを開く",
            Filter = "Audio Ayatori profile (*.audio-ayatori.json)|*.audio-ayatori.json|JSON (*.json)|*.json",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var loaded = AudioProfileJson.Deserialize(File.ReadAllText(dialog.FileName));
            if (loaded.SchemaVersion > AudioProfile.CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"このプロファイルは新しいschema v{loaded.SchemaVersion}です。対応はv{AudioProfile.CurrentSchemaVersion}までです。");
            }

            if (loaded.Nodes is null || loaded.Connections is null)
            {
                throw new InvalidDataException("nodesまたはconnectionsがnullです。");
            }

            var validation = _validator.Validate(loaded);
            var errors = validation.Errors.ToArray();
            if (errors.Length > 0)
            {
                throw new InvalidDataException(
                    "不正なグラフです: " + string.Join(" ", errors.Select(error => error.Message)));
            }

            SetProfile(loaded);
            SetStatus($"開きました: {dialog.FileName}");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "プロファイルを開けません", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void NodeNameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        CommitNodeName();

    private void NodeNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        CommitNodeName();
        GraphEditor.Focus();
        e.Handled = true;
    }

    private void GainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        GainValueText.Text = $"{e.NewValue:0.0} dB";
        if (_updatingInspector || _selectedConnectionId is not Guid connectionId)
        {
            return;
        }

        UpdateConnection(connectionId, connection => connection with { GainDb = e.NewValue });
    }

    private void MuteCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || _selectedConnectionId is not Guid connectionId)
        {
            return;
        }

        UpdateConnection(connectionId, connection => connection with
        {
            Muted = MuteCheckBox.IsChecked == true,
        });
    }

    private void DeleteSelection_Click(object sender, RoutedEventArgs e) =>
        DeleteCurrentSelection();

    private void DeleteCurrentSelection()
    {
        if (_selectedConnectionId is Guid connectionId)
        {
            _profile = _profile with
            {
                Connections = _profile.Connections
                    .Where(connection => connection.Id != connectionId)
                    .ToArray(),
            };
            ClearSelection();
            ProfileChanged("接続を削除しました。");
            return;
        }

        if (_selectedNodeId is not Guid nodeId)
        {
            return;
        }

        _profile = _profile with
        {
            Nodes = _profile.Nodes.Where(node => node.Id != nodeId).ToArray(),
            Connections = _profile.Connections
                .Where(connection => connection.SourceNodeId != nodeId && connection.TargetNodeId != nodeId)
                .ToArray(),
        };
        ClearSelection();
        ProfileChanged("ノードと関連する接続を削除しました。");
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        if (_closeInProgress)
        {
            return;
        }

        _closeInProgress = true;
        IsEnabled = false;
        SetStatus("音声リソースを終了しています…");
        _audioEngine.SnapshotChanged -= AudioEngine_SnapshotChanged;
        GraphEditor.IsRoutingActive = false;
        try
        {
            await _audioEngine.DisposeAsync();
        }
        catch
        {
            // The application is exiting; every best-effort cleanup path has run.
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    private void RefreshEndpoints()
    {
        try
        {
            var selectedId = (EndpointList.SelectedItem as AudioEndpointDescriptor)?.Id;
            var endpoints = _endpointCatalog.GetActiveEndpoints();
            EndpointList.ItemsSource = endpoints;
            EndpointList.SelectedItem = endpoints.FirstOrDefault(endpoint =>
                    string.Equals(endpoint.Id, selectedId, StringComparison.OrdinalIgnoreCase)) ??
                endpoints.FirstOrDefault(endpoint => endpoint.IsDefault) ??
                endpoints.FirstOrDefault();

            var captures = endpoints.Count(endpoint => endpoint.Flow == EndpointFlow.Capture);
            var renders = endpoints.Count(endpoint => endpoint.Flow == EndpointFlow.Render);
            var virtualEndpoints = endpoints.Count(endpoint => endpoint.IsVirtual);
            SetStatus(
                $"有効なWindowsエンドポイント: 録音 {captures} / 再生 {renders} / 仮想 {virtualEndpoints}");
        }
        catch (Exception exception)
        {
            EndpointList.ItemsSource = null;
            UpdateEndpointButtons(null);
            MessageBox.Show(this, exception.Message, "デバイス列挙に失敗", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RefreshVirtualCablesAsync(bool showErrorDialog)
    {
        var selectedId = (VirtualCableList.SelectedItem as VirtualCableInfo)?.PortId;
        try
        {
            var cables = await _portControlClient.ListCablesAsync();
            VirtualCableList.ItemsSource = cables;
            VirtualCableList.SelectedItem = cables.FirstOrDefault(cable => cable.PortId == selectedId);
            VirtualCableStatusText.Text = cables.Count == 0
                ? "作成済みケーブルはありません"
                : $"{cables.Count} / {DriverIoctl.MaximumCableCount} cables";
        }
        catch (Exception exception)
        {
            VirtualCableList.ItemsSource = null;
            VirtualCableStatusText.Text = exception.Message;
            if (showErrorDialog)
            {
                ShowVirtualCableError(exception, "仮想ケーブル一覧を取得できません");
            }
        }
    }

    private void SetVirtualCableBusy(bool isBusy, string? message = null)
    {
        _virtualCableBusy = isBusy;
        CreateVirtualCableButton.IsEnabled = !isBusy;
        RefreshVirtualCablesButton.IsEnabled = !isBusy;
        VirtualCableNameBox.IsEnabled = !isBusy;
        RemoveVirtualCableButton.IsEnabled =
            !isBusy && VirtualCableList.SelectedItem is VirtualCableInfo;
        if (message is not null)
        {
            VirtualCableStatusText.Text = message;
        }
    }

    private void ShowVirtualCableError(Exception exception, string title)
    {
        VirtualCableStatusText.Text = exception.Message;
        MessageBox.Show(
            this,
            exception.Message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private string NextVirtualCableName()
    {
        var existing = (VirtualCableList.ItemsSource as IEnumerable<VirtualCableInfo>)?
            .Select(cable => cable.Name)
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase) ?? [];
        for (var index = 1; index <= DriverIoctl.MaximumCableCount; index++)
        {
            var candidate = $"Audio Ayatori Cable {index}";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }

        return "Audio Ayatori Cable";
    }

    private int CountAudioAyatoriEndpoints() =>
        _endpointCatalog.GetActiveEndpoints().Count(endpoint =>
            endpoint.Name.Contains("Audio Ayatori", StringComparison.OrdinalIgnoreCase));

    private int? TryCountAudioAyatoriEndpoints()
    {
        try
        {
            return CountAudioAyatoriEndpoints();
        }
        catch
        {
            return null;
        }
    }

    private async Task WaitForEndpointCountAsync(
        Func<int, bool> condition,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(350);
            try
            {
                if (condition(CountAudioAyatoriEndpoints()))
                {
                    return;
                }
            }
            catch
            {
                // The final RefreshEndpoints call owns user-facing enumeration
                // errors; transient PnP enumeration failures only stop polling.
                return;
            }
        }
    }

    private void EndpointList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateEndpointButtons(EndpointList.SelectedItem as AudioEndpointDescriptor);

    private void UpdateEndpointButtons(AudioEndpointDescriptor? endpoint)
    {
        AddCaptureButton.IsEnabled = endpoint?.Supports(NodeKind.Capture) == true;
        AddLoopbackButton.IsEnabled = endpoint?.Supports(NodeKind.Loopback) == true;
        AddRenderButton.IsEnabled = endpoint?.Supports(NodeKind.Render) == true;
    }

    private bool TryGetSelectedEndpoint(
        NodeKind requestedKind,
        out AudioEndpointDescriptor endpoint)
    {
        if (EndpointList.SelectedItem is AudioEndpointDescriptor selected &&
            selected.Supports(requestedKind))
        {
            endpoint = selected;
            return true;
        }

        endpoint = null!;
        var label = EndpointRoutingPolicy.GetRequiredFlow(requestedKind) == EndpointFlow.Capture
            ? "録音（Capture）"
            : "再生（Render）";
        MessageBox.Show(
            this,
            $"左の一覧から{label}エンドポイントを選択してください。",
            "選択が必要です",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        return false;
    }

    private void AddEndpointNode(AudioEndpointDescriptor endpoint, NodeKind kind)
    {
        var node = new AudioNode(
            Guid.NewGuid(),
            endpoint.Name,
            kind,
            endpoint.Id,
            KindX(kind),
            NextY(kind));
        AddNode(node);
    }

    private void AddNode(AudioNode node)
    {
        _profile = _profile with { Nodes = _profile.Nodes.Append(node).ToArray() };
        GraphEditor.SetProfile(_profile);
        SelectNode(node.Id);
        ProfileChanged($"{node.Kind}ノードを追加しました。");
    }

    private void AddConnection(Guid sourceNodeId, Guid targetNodeId)
    {
        var connection = new AudioConnection(Guid.NewGuid(), sourceNodeId, targetNodeId);
        var candidate = _profile with
        {
            Connections = _profile.Connections.Append(connection).ToArray(),
        };
        var error = _validator.Validate(candidate).Errors.FirstOrDefault();
        if (error is not null)
        {
            MessageBox.Show(this, error.Message, "接続できません", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (error.Code == GraphValidationCodes.Cycle)
            {
                // Keep the rejected path visible after the modal explanation closes.
                GraphEditor.ShowCycleWarning(sourceNodeId, targetNodeId);
            }

            return;
        }

        _profile = candidate;
        GraphEditor.SetProfile(_profile);
        SelectConnection(connection.Id);
        ProfileChanged("接続を追加しました。");
    }

    private void MoveNode(Guid nodeId, double x, double y)
    {
        _profile = GraphEditor.Profile;
        UpdateGraphSummary();
        if (_audioEngine.Snapshot.IsRunning)
        {
            SetStatus("表示位置を変更しました。音声経路には影響しません。");
        }
    }

    private void SelectNode(Guid nodeId)
    {
        var node = _profile.Nodes.FirstOrDefault(candidate => candidate.Id == nodeId);
        if (node is null)
        {
            ClearSelection();
            return;
        }

        _selectedNodeId = nodeId;
        _selectedConnectionId = null;
        _updatingInspector = true;
        try
        {
            SelectionTypeText.Text = node.Kind.ToString().ToUpperInvariant();
            NodeNameBox.IsEnabled = true;
            NodeNameBox.Text = node.Name;
            GainSlider.IsEnabled = false;
            GainSlider.Value = 0d;
            MuteCheckBox.IsEnabled = false;
            MuteCheckBox.IsChecked = false;
            DeleteSelectionButton.IsEnabled = true;
            GraphEditor.SelectNode(nodeId);
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private void SelectConnection(Guid connectionId)
    {
        var connection = _profile.Connections.FirstOrDefault(candidate => candidate.Id == connectionId);
        if (connection is null)
        {
            ClearSelection();
            return;
        }

        _selectedNodeId = null;
        _selectedConnectionId = connectionId;
        _updatingInspector = true;
        try
        {
            SelectionTypeText.Text = "CONNECTION";
            NodeNameBox.Text = string.Empty;
            NodeNameBox.IsEnabled = false;
            GainSlider.IsEnabled = true;
            GainSlider.Value = Math.Clamp(connection.GainDb, GainSlider.Minimum, GainSlider.Maximum);
            GainValueText.Text = $"{connection.GainDb:0.0} dB";
            MuteCheckBox.IsEnabled = true;
            MuteCheckBox.IsChecked = connection.Muted;
            DeleteSelectionButton.IsEnabled = true;
            GraphEditor.SelectConnection(connectionId);
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private void ClearSelection()
    {
        _selectedNodeId = null;
        _selectedConnectionId = null;
        _updatingInspector = true;
        try
        {
            SelectionTypeText.Text = "未選択";
            NodeNameBox.Text = string.Empty;
            NodeNameBox.IsEnabled = false;
            GainSlider.Value = 0d;
            GainSlider.IsEnabled = false;
            MuteCheckBox.IsChecked = false;
            MuteCheckBox.IsEnabled = false;
            DeleteSelectionButton.IsEnabled = false;
            GraphEditor.SelectNode(null);
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private void CommitNodeName()
    {
        if (_selectedNodeId is not Guid nodeId)
        {
            return;
        }

        var name = NodeNameBox.Text.Trim();
        if (name.Length == 0)
        {
            var current = _profile.Nodes.First(node => node.Id == nodeId);
            NodeNameBox.Text = current.Name;
            return;
        }

        _profile = _profile with
        {
            Nodes = _profile.Nodes
                .Select(node => node.Id == nodeId ? node with { Name = name } : node)
                .ToArray(),
        };
        GraphEditor.SetProfile(_profile);
        ProfileChanged("ノード名を変更しました。");
    }

    private void UpdateConnection(Guid connectionId, Func<AudioConnection, AudioConnection> update)
    {
        _profile = _profile with
        {
            Connections = _profile.Connections
                .Select(connection => connection.Id == connectionId ? update(connection) : connection)
                .ToArray(),
        };
        GraphEditor.SetProfile(_profile);
        ProfileChanged("接続パラメーターを変更しました。", quiet: true);
    }

    private void SetProfile(AudioProfile profile)
    {
        _profile = profile;
        ProfileTitleText.Text = profile.Name;
        GraphEditor.SetProfile(profile);
        ClearSelection();
        UpdateGraphSummary();
    }

    private void ProfileChanged(string message, bool quiet = false)
    {
        GraphEditor.SetProfile(_profile);
        UpdateGraphSummary();
        if (_audioEngine.Snapshot.IsRunning)
        {
            GraphEditor.IsRoutingActive = false;
            SetStatus("グラフを変更しました。誤表示を防ぐためフロー表示を停止しています。音声へは停止・再開始で反映します。");
        }
        else if (!quiet)
        {
            SetStatus(message);
        }
    }

    private void AudioEngine_SnapshotChanged(object? sender, AudioEngineSnapshot snapshot)
    {
        _ = Dispatcher.InvokeAsync(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(AudioEngineSnapshot snapshot)
    {
        GraphEditor.IsRoutingActive = snapshot.IsRunning;
        RuntimeEndpointList.ItemsSource = snapshot.Endpoints;
        EngineStateText.Text = snapshot.IsRunning
            ? $"実行中 · {snapshot.Endpoints.Count} endpoints"
            : snapshot.LastError is null ? "停止中" : $"停止 · {snapshot.LastError}";
        EngineStateText.Foreground = snapshot.IsRunning
            ? System.Windows.Media.Brushes.LightGreen
            : System.Windows.Media.Brushes.LightGray;
        SetEngineButtons(isBusy: false, isRunning: snapshot.IsRunning);
    }

    private void SetEngineButtons(bool isBusy, bool isRunning)
    {
        StartButton.IsEnabled = !isBusy && !isRunning;
        StopButton.IsEnabled = !isBusy && isRunning;
        LowLatencyCheckBox.IsEnabled = !isBusy && !isRunning;
        LimiterCheckBox.IsEnabled = !isBusy && !isRunning;
    }

    private void UpdateGraphSummary()
    {
        var validation = _validator.Validate(_profile);
        var errors = validation.Errors.Count();
        var warnings = validation.Warnings.Count();
        GraphSummaryText.Text = $"{_profile.Nodes.Count} nodes · {_profile.Connections.Count} connections · {errors} errors · {warnings} warnings";
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private double NextY(NodeKind kind)
    {
        var count = _profile.Nodes.Count(node => node.Kind == kind);
        return 48d + count * 112d;
    }

    private static double KindX(NodeKind kind) => kind switch
    {
        NodeKind.Capture or NodeKind.Loopback => 52d,
        NodeKind.Mixer => 405d,
        NodeKind.Render => 785d,
        _ => 52d,
    };

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var result = new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        return string.IsNullOrWhiteSpace(result) ? "audio-ayatori-profile" : result;
    }
}
