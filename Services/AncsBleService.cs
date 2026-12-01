using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Chime.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace Chime.Services;

public sealed class AncsBleService : IAsyncDisposable
{
    private readonly SettingsStore _settings;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _controlPointGate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly List<string> _logs = new();
    private readonly ConcurrentDictionary<string, string> _appNameCache = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _cts;
    private Task? _monitorTask;
    private DeviceWatcher? _deviceWatcher;

    private GattServiceProvider? _serviceProvider;
    private BluetoothLEAdvertisementPublisher? _solicitationPublisher;

    private BluetoothLEDevice? _device;
    private GattDeviceService? _ancsService;
    private GattCharacteristic? _notificationSource;
    private GattCharacteristic? _controlPoint;
    private GattCharacteristic? _dataSource;

    private PendingDataSourceRequest? _pendingRequest;
    private readonly object _pendingLock = new();

    private string _phase = "idle";
    private string _statusText = "Starting Bluetooth";
    private bool _isAdvertising;
    private AdapterStatus _adapterStatus = new();
    private List<BleDeviceSummary> _pairedDevices = new();

    public event Action<ConnectionSnapshot>? StatusChanged;
    public event Action<NotificationItem>? NotificationReceived;
    public event Action<uint>? NotificationRemoved;

    public AncsBleService(SettingsStore settings)
    {
        _settings = settings;
    }

    public async Task StartAsync()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        await CheckAdapterAsync();

        if (_adapterStatus.Available && _adapterStatus.LowEnergySupported)
        {
            if (_settings.Current.AutoAdvertise && _adapterStatus.PeripheralRoleSupported)
            {
                await StartAdvertisingAsync();
            }

            StartDeviceWatcher();
            await RefreshPairedDevicesAsync();
            _monitorTask = Task.Run(() => MonitorLoopAsync(_cts.Token));
        }
        else
        {
            SetState("error", string.IsNullOrWhiteSpace(_adapterStatus.Error)
                ? "Bluetooth LE adapter unavailable"
                : _adapterStatus.Error);
        }
    }

    public ConnectionSnapshot GetSnapshot()
    {
        lock (_stateLock)
        {
            return new ConnectionSnapshot
            {
                Phase = _phase,
                StatusText = _statusText,
                ConnectedDeviceId = _device?.DeviceId,
                ConnectedDeviceName = _device?.Name,
                IsAdvertising = _isAdvertising,
                Adapter = new AdapterStatus
                {
                    Available = _adapterStatus.Available,
                    LowEnergySupported = _adapterStatus.LowEnergySupported,
                    PeripheralRoleSupported = _adapterStatus.PeripheralRoleSupported,
                    AdapterName = _adapterStatus.AdapterName,
                    Error = _adapterStatus.Error
                },
                PairedDevices = _pairedDevices.Select(d => new BleDeviceSummary
                {
                    Id = d.Id,
                    Name = d.Name,
                    IsConnected = d.IsConnected,
                    IsPaired = d.IsPaired,
                    HasAncs = d.HasAncs
                }).ToList(),
                RecentLogs = _logs.ToList()
            };
        }
    }

    public async Task SetAdvertisingAsync(bool enable)
    {
        _settings.SetAutoAdvertise(enable);
        if (enable)
        {
            await StartAdvertisingAsync();
        }
        else
        {
            StopAdvertising();
        }

        EmitStatus();
    }

    public async Task RefreshPairedDevicesAsync()
    {
        try
        {
            var selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var infos = await DeviceInformation.FindAllAsync(selector);
            var list = new List<BleDeviceSummary>();

            foreach (var info in infos)
            {
                var isConnected = _device is not null &&
                                  string.Equals(_device.DeviceId, info.Id, StringComparison.OrdinalIgnoreCase) &&
                                  _device.ConnectionStatus == BluetoothConnectionStatus.Connected;

                list.Add(new BleDeviceSummary
                {
                    Id = info.Id,
                    Name = string.IsNullOrWhiteSpace(info.Name) ? "Bluetooth device" : info.Name,
                    IsPaired = true,
                    IsConnected = isConnected,
                    HasAncs = isConnected && _ancsService is not null
                });
            }

            // Sort likely Apple / iPhone devices to the top
            list = list
                .OrderByDescending(d => d.IsConnected)
                .ThenByDescending(d => string.Equals(d.Id, _settings.Current.PreferredDeviceId, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => IsLikelyIphone(d.Name))
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            lock (_stateLock)
            {
                _pairedDevices = list;
            }

            EmitStatus();
        }
        catch (Exception ex)
        {
            Log($"Device scan failed: {ex.Message}");
        }
    }

    public async Task<bool> ConnectToDeviceAsync(string deviceId, bool userInitiated = false)
    {
        await _connectGate.WaitAsync();
        try
        {
            if (_device is not null &&
                string.Equals(_device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) &&
                _ancsService is not null &&
                _device.ConnectionStatus == BluetoothConnectionStatus.Connected)
            {
                return true;
            }

            await DisconnectInternalAsync();
            SetState("connecting", "Connecting to iPhone");

            var device = await BluetoothLEDevice.FromIdAsync(deviceId);
            if (device is null)
            {
                if (userInitiated)
                {
                    Log("Could not open selected Bluetooth LE device.");
                    SetState(_isAdvertising ? "advertising" : "idle", "Could not open device");
                }

                return false;
            }

            var serviceResult = await device.GetGattServicesForUuidAsync(
                AncsProtocol.ServiceUuid,
                BluetoothCacheMode.Uncached);

            if (serviceResult.Status != GattCommunicationStatus.Success || serviceResult.Services.Count == 0)
            {
                if (userInitiated)
                {
                    Log($"{device.Name}: ANCS not available yet ({serviceResult.Status}). Check \"Share System Notifications\" on iPhone.");
                    SetState(_isAdvertising ? "advertising" : "idle", "ANCS not enabled on device");
                }

                device.Dispose();
                return false;
            }

            var ancsService = serviceResult.Services[0];

            var notifSource = await GetCharacteristicAsync(ancsService, AncsProtocol.NotificationSourceUuid);
            var controlPoint = await GetCharacteristicAsync(ancsService, AncsProtocol.ControlPointUuid);
            var dataSource = await GetCharacteristicAsync(ancsService, AncsProtocol.DataSourceUuid);

            if (notifSource is null || controlPoint is null || dataSource is null)
            {
                Log($"{device.Name}: ANCS service missing expected characteristics.");
                ancsService.Dispose();
                device.Dispose();
                SetState(_isAdvertising ? "advertising" : "idle", "Waiting for iPhone");
                return false;
            }

            // ANCS requires an encrypted BLE link
            notifSource.ProtectionLevel = GattProtectionLevel.EncryptionRequired;
            controlPoint.ProtectionLevel = GattProtectionLevel.EncryptionRequired;
            dataSource.ProtectionLevel = GattProtectionLevel.EncryptionRequired;

            dataSource.ValueChanged += OnDataSourceValueChanged;
            notifSource.ValueChanged += OnNotificationSourceValueChanged;

            // Apple ANCS spec: subscribe to Data Source BEFORE Notification Source
            var dsStatus = await dataSource.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);

            if (dsStatus != GattCommunicationStatus.Success)
            {
                Log($"{device.Name}: Data Source subscribe failed ({dsStatus}). Pair & allow notifications on iPhone.");
                dataSource.ValueChanged -= OnDataSourceValueChanged;
                notifSource.ValueChanged -= OnNotificationSourceValueChanged;
                ancsService.Dispose();
                device.Dispose();
                SetState(_isAdvertising ? "advertising" : "idle", "Permission needed on iPhone");
                return false;
            }

            var nsStatus = await notifSource.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);

            if (nsStatus != GattCommunicationStatus.Success)
            {
                Log($"{device.Name}: Notification Source subscribe failed ({nsStatus}).");
                dataSource.ValueChanged -= OnDataSourceValueChanged;
                notifSource.ValueChanged -= OnNotificationSourceValueChanged;
                ancsService.Dispose();
                device.Dispose();
                SetState(_isAdvertising ? "advertising" : "idle", "Subscription failed");
                return false;
            }

            device.ConnectionStatusChanged += OnDeviceConnectionStatusChanged;

            _device = device;
            _ancsService = ancsService;
            _notificationSource = notifSource;
            _controlPoint = controlPoint;
            _dataSource = dataSource;

            _settings.SetPreferredDevice(device.DeviceId);
            Log($"Connected to {device.Name} via ANCS.");
            SetState("connected", $"Listening to {device.Name}");
            await RefreshPairedDevicesAsync();
            return true;
        }
        catch (Exception ex)
        {
            Log($"ANCS connection error: {ex.Message}");
            await DisconnectInternalAsync();
            SetState(_isAdvertising ? "advertising" : "idle", "Waiting for iPhone");
            return false;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public async Task ReconnectAsync()
    {
        await _connectGate.WaitAsync();
        try
        {
            await DisconnectInternalAsync();
        }
        finally
        {
            _connectGate.Release();
        }

        await RefreshPairedDevicesAsync();
        await TryAutoConnectOnceAsync();
    }

    public async Task<bool> PerformNotificationActionAsync(uint uid, bool positive)
    {
        if (_controlPoint is null)
        {
            return false;
        }

        await _controlPointGate.WaitAsync();
        try
        {
            var packet = AncsProtocol.BuildPerformActionCommand(uid, positive);
            var status = await _controlPoint.WriteValueAsync(
                packet.AsBuffer(),
                GattWriteOption.WriteWithResponse);

            if (status == GattCommunicationStatus.Success)
            {
                Log($"Sent {(positive ? "positive" : "dismiss")} action for notification #{uid}.");
                return true;
            }

            Log($"Action write failed ({status}) for notification #{uid}.");
            return false;
        }
        catch (Exception ex)
        {
            Log($"Action failed: {ex.Message}");
            return false;
        }
        finally
        {
            _controlPointGate.Release();
        }
    }

    private async Task CheckAdapterAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null)
            {
                _adapterStatus = new AdapterStatus
                {
                    Available = false,
                    Error = "No Bluetooth adapter found."
                };
                return;
            }

            string adapterName = "Bluetooth Adapter";
            try
            {
                var info = await DeviceInformation.CreateFromIdAsync(adapter.DeviceId);
                if (!string.IsNullOrWhiteSpace(info?.Name))
                {
                    adapterName = info.Name;
                }
            }
            catch
            {
                // Ignore name lookup errors
            }

            _adapterStatus = new AdapterStatus
            {
                Available = true,
                LowEnergySupported = adapter.IsLowEnergySupported,
                PeripheralRoleSupported = adapter.IsPeripheralRoleSupported,
                AdapterName = adapterName
            };

            Log($"Adapter ready: {adapterName} (LE={adapter.IsLowEnergySupported}, Peripheral={adapter.IsPeripheralRoleSupported})");
        }
        catch (Exception ex)
        {
            _adapterStatus = new AdapterStatus
            {
                Available = false,
                Error = ex.Message
            };
        }
    }

    private async Task StartAdvertisingAsync()
    {
        if (_isAdvertising)
        {
            return;
        }

        bool startedAny = false;

        // 1. Host a lightweight connectable GATT server so Windows accepts incoming iPhone BLE links
        try
        {
            var providerResult = await GattServiceProvider.CreateAsync(AncsProtocol.CompanionServiceUuid);
            if (providerResult.Error == BluetoothError.Success)
            {
                _serviceProvider = providerResult.ServiceProvider;
                var charParams = new GattLocalCharacteristicParameters
                {
                    CharacteristicProperties = GattCharacteristicProperties.Read,
                    ReadProtectionLevel = GattProtectionLevel.Plain,
                    StaticValue = System.Text.Encoding.UTF8.GetBytes("Chime ANCS").AsBuffer()
                };
                await _serviceProvider.Service.CreateCharacteristicAsync(
                    AncsProtocol.CompanionInfoCharUuid,
                    charParams);

                _serviceProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
                {
                    IsConnectable = true,
                    IsDiscoverable = true
                });

                startedAny = true;
                Log("BLE peripheral GATT server advertising.");
            }
        }
        catch (Exception ex)
        {
            Log($"GATT server advertising note: {ex.Message}");
        }

        // 2. Publish 128-bit ANCS Service Solicitation advertisement so iPhone recognizes ANCS consumer
        try
        {
            var publisher = new BluetoothLEAdvertisementPublisher();
            var section = new BluetoothLEAdvertisementDataSection(
                AncsProtocol.AdTypeServiceSolicitation128,
                AncsProtocol.AncsSolicitationUuidBytes.AsBuffer());
            publisher.Advertisement.DataSections.Add(section);
            publisher.StatusChanged += (_, args) =>
            {
                if (args.Error != BluetoothError.Success)
                {
                    Log($"ANCS solicitation status: {args.Status} ({args.Error})");
                }
            };
            publisher.Start();
            _solicitationPublisher = publisher;
            startedAny = true;
            Log("ANCS BLE solicitation active.");
        }
        catch (Exception ex)
        {
            Log($"ANCS solicitation note: {ex.Message}");
        }

        _isAdvertising = startedAny;
        if (_device is null)
        {
            SetState(_isAdvertising ? "advertising" : "idle",
                _isAdvertising ? "Waiting for iPhone" : "Ready to connect");
        }
    }

    private void StopAdvertising()
    {
        try
        {
            _solicitationPublisher?.Stop();
        }
        catch
        {
            // Ignore
        }
        _solicitationPublisher = null;

        try
        {
            _serviceProvider?.StopAdvertising();
        }
        catch
        {
            // Ignore
        }
        _serviceProvider = null;

        _isAdvertising = false;
        if (_device is null)
        {
            SetState("idle", "Advertising paused");
        }
    }

    private void StartDeviceWatcher()
    {
        try
        {
            var selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            _deviceWatcher = DeviceInformation.CreateWatcher(selector);
            _deviceWatcher.Added += (_, _) => _ = RefreshPairedDevicesAsync();
            _deviceWatcher.Removed += (_, _) => _ = RefreshPairedDevicesAsync();
            _deviceWatcher.Updated += (_, _) => _ = RefreshPairedDevicesAsync();
            _deviceWatcher.Start();
        }
        catch (Exception ex)
        {
            Log($"Device watcher error: {ex.Message}");
        }
    }

    private async Task MonitorLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_device is null || _ancsService is null ||
                    _device.ConnectionStatus != BluetoothConnectionStatus.Connected)
                {
                    await TryAutoConnectOnceAsync();
                }
            }
            catch (Exception ex)
            {
                Log($"Monitor error: {ex.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(8), token);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
    }

    private async Task TryAutoConnectOnceAsync()
    {
        await RefreshPairedDevicesAsync();

        List<BleDeviceSummary> candidates;
        lock (_stateLock)
        {
            candidates = _pairedDevices.ToList();
        }

        if (candidates.Count == 0)
        {
            if (_device is null)
            {
                SetState(_isAdvertising ? "advertising" : "idle", "Waiting for iPhone");
            }
            return;
        }

        foreach (var candidate in candidates)
        {
            if (_cts?.IsCancellationRequested == true)
            {
                return;
            }

            if (await ConnectToDeviceAsync(candidate.Id, userInitiated: false))
            {
                return;
            }
        }

        if (_device is null)
        {
            SetState(_isAdvertising ? "advertising" : "idle", "Waiting for iPhone");
        }
    }

    private void OnDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
        {
            Log($"{sender.Name} disconnected. Will reconnect automatically.");
            _ = Task.Run(async () =>
            {
                await _connectGate.WaitAsync();
                try
                {
                    await DisconnectInternalAsync();
                    SetState(_isAdvertising ? "advertising" : "idle", "iPhone disconnected — waiting");
                }
                finally
                {
                    _connectGate.Release();
                }

                await RefreshPairedDevicesAsync();
            });
        }
    }

    private void OnNotificationSourceValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = args.CharacteristicValue.ToArray();
        if (!AncsProtocol.TryParseNotificationSource(bytes, out var evt))
        {
            return;
        }

        if (evt.EventId == AncsProtocol.EventNotificationRemoved)
        {
            NotificationRemoved?.Invoke(evt.NotificationUid);
            return;
        }

        if (evt.EventId == AncsProtocol.EventNotificationAdded ||
            evt.EventId == AncsProtocol.EventNotificationModified)
        {
            _ = Task.Run(() => FetchAndEmitNotificationAsync(evt));
        }
    }

    private async Task FetchAndEmitNotificationAsync(AncsProtocol.NotificationSourceEvent evt)
    {
        var attrs = await RequestNotificationAttributesAsync(
            evt.NotificationUid,
            evt.HasPositiveAction,
            evt.HasNegativeAction);

        if (attrs is null)
        {
            return;
        }

        var appId = attrs.GetValueOrDefault(AncsProtocol.AttrAppIdentifier, string.Empty);
        var title = attrs.GetValueOrDefault(AncsProtocol.AttrTitle, string.Empty);
        var subtitle = attrs.GetValueOrDefault(AncsProtocol.AttrSubtitle, string.Empty);
        var message = attrs.GetValueOrDefault(AncsProtocol.AttrMessage, string.Empty);
        var rawDate = attrs.GetValueOrDefault(AncsProtocol.AttrDate, string.Empty);
        var posLabel = attrs.GetValueOrDefault(AncsProtocol.AttrPositiveActionLabel, string.Empty);
        var negLabel = attrs.GetValueOrDefault(AncsProtocol.AttrNegativeActionLabel, string.Empty);

        var appName = await ResolveAppDisplayNameAsync(appId);

        var item = new NotificationItem
        {
            Uid = evt.NotificationUid,
            AppIdentifier = appId,
            AppName = appName,
            Title = string.IsNullOrWhiteSpace(title) ? appName : title,
            Subtitle = subtitle,
            Message = message,
            Category = AncsProtocol.FormatCategory(evt.Category),
            ReceivedAt = AncsProtocol.ParseAncsDate(rawDate),
            PreExisting = evt.IsPreExisting,
            Silent = evt.IsSilent,
            Important = evt.IsImportant,
            HasPositiveAction = evt.HasPositiveAction,
            HasNegativeAction = evt.HasNegativeAction,
            PositiveActionLabel = string.IsNullOrWhiteSpace(posLabel) ? "Open" : posLabel,
            NegativeActionLabel = string.IsNullOrWhiteSpace(negLabel) ? "Dismiss" : negLabel
        };

        NotificationReceived?.Invoke(item);
    }

    private async Task<Dictionary<byte, string>?> RequestNotificationAttributesAsync(
        uint uid,
        bool includePositive,
        bool includeNegative)
    {
        if (_controlPoint is null)
        {
            return null;
        }

        await _controlPointGate.WaitAsync();
        try
        {
            var (packet, expectedCount) = AncsProtocol.BuildGetNotificationAttributesCommand(
                uid, includePositive, includeNegative);

            var pending = new PendingDataSourceRequest(
                AncsProtocol.CmdGetNotificationAttributes,
                uid,
                expectedCount);

            lock (_pendingLock)
            {
                _pendingRequest = pending;
            }

            var status = await _controlPoint.WriteValueAsync(
                packet.AsBuffer(),
                GattWriteOption.WriteWithResponse);

            if (status != GattCommunicationStatus.Success)
            {
                ClearPending(pending);
                return null;
            }

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                var result = await pending.Completion.Task.WaitAsync(timeoutCts.Token);
                return result.NotificationAttributes;
            }
            catch (TimeoutException)
            {
                ClearPending(pending);
                return null;
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            _controlPointGate.Release();
        }
    }

    private async Task<string> ResolveAppDisplayNameAsync(string appIdentifier)
    {
        if (string.IsNullOrWhiteSpace(appIdentifier))
        {
            return "iPhone";
        }

        if (_appNameCache.TryGetValue(appIdentifier, out var cached))
        {
            return cached;
        }

        var stored = _settings.GetCachedDisplayName(appIdentifier);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            _appNameCache[appIdentifier] = stored;
            return stored;
        }

        if (_controlPoint is not null)
        {
            await _controlPointGate.WaitAsync();
            try
            {
                var packet = AncsProtocol.BuildGetAppDisplayNameCommand(appIdentifier);
                var pending = new PendingDataSourceRequest(AncsProtocol.CmdGetAppAttributes, 0, 1);
                lock (_pendingLock)
                {
                    _pendingRequest = pending;
                }

                var status = await _controlPoint.WriteValueAsync(
                    packet.AsBuffer(),
                    GattWriteOption.WriteWithResponse);

                if (status == GattCommunicationStatus.Success)
                {
                    using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2.5));
                    try
                    {
                        var result = await pending.Completion.Task.WaitAsync(timeoutCts.Token);
                        if (!string.IsNullOrWhiteSpace(result.AppDisplayName))
                        {
                            _appNameCache[appIdentifier] = result.AppDisplayName;
                            return result.AppDisplayName;
                        }
                    }
                    catch (TimeoutException)
                    {
                        ClearPending(pending);
                    }
                }
                else
                {
                    ClearPending(pending);
                }
            }
            catch
            {
                // Fall back to known name map
            }
            finally
            {
                _controlPointGate.Release();
            }
        }

        var fallback = AncsProtocol.FallbackAppName(appIdentifier);
        _appNameCache[appIdentifier] = fallback;
        return fallback;
    }

    private void OnDataSourceValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var chunk = args.CharacteristicValue.ToArray();
        if (chunk.Length == 0)
        {
            return;
        }

        PendingDataSourceRequest? pending;
        lock (_pendingLock)
        {
            pending = _pendingRequest;
            if (pending is null)
            {
                return;
            }

            pending.Buffer.AddRange(chunk);
            var span = pending.Buffer.ToArray().AsSpan();

            if (pending.CommandId == AncsProtocol.CmdGetNotificationAttributes)
            {
                if (AncsProtocol.TryParseNotificationAttributesResponse(
                        span, pending.ExpectedUid, pending.ExpectedAttributeCount, out var attrs))
                {
                    _pendingRequest = null;
                    pending.Completion.TrySetResult(new DataSourceResult(attrs, null));
                }
            }
            else if (pending.CommandId == AncsProtocol.CmdGetAppAttributes)
            {
                if (AncsProtocol.TryParseAppAttributesResponse(span, out _, out var displayName))
                {
                    _pendingRequest = null;
                    pending.Completion.TrySetResult(new DataSourceResult(null, displayName));
                }
            }
        }
    }

    private void ClearPending(PendingDataSourceRequest pending)
    {
        lock (_pendingLock)
        {
            if (ReferenceEquals(_pendingRequest, pending))
            {
                _pendingRequest = null;
            }
        }
    }

    private static async Task<GattCharacteristic?> GetCharacteristicAsync(GattDeviceService service, Guid uuid)
    {
        var result = await service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached);
        return result.Status == GattCommunicationStatus.Success && result.Characteristics.Count > 0
            ? result.Characteristics[0]
            : null;
    }

    private async Task DisconnectInternalAsync()
    {
        if (_notificationSource is not null)
        {
            _notificationSource.ValueChanged -= OnNotificationSourceValueChanged;
            try
            {
                await _notificationSource.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None);
            }
            catch
            {
                // Device may already be gone
            }
            _notificationSource = null;
        }

        if (_dataSource is not null)
        {
            _dataSource.ValueChanged -= OnDataSourceValueChanged;
            try
            {
                await _dataSource.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None);
            }
            catch
            {
                // Ignore
            }
            _dataSource = null;
        }

        _controlPoint = null;

        _ancsService?.Dispose();
        _ancsService = null;

        if (_device is not null)
        {
            _device.ConnectionStatusChanged -= OnDeviceConnectionStatusChanged;
            _device.Dispose();
            _device = null;
        }
    }

    private void SetState(string phase, string statusText)
    {
        lock (_stateLock)
        {
            _phase = phase;
            _statusText = statusText;
        }

        EmitStatus();
    }

    private void EmitStatus()
    {
        StatusChanged?.Invoke(GetSnapshot());
    }

    private void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        lock (_stateLock)
        {
            _logs.Insert(0, line);
            if (_logs.Count > 25)
            {
                _logs.RemoveAt(_logs.Count - 1);
            }
        }

        EmitStatus();
    }

    private static bool IsLikelyIphone(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("iPad", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Apple", StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_monitorTask is not null)
        {
            try { await _monitorTask; } catch { }
        }

        if (_deviceWatcher is not null)
        {
            try { _deviceWatcher.Stop(); } catch { }
            _deviceWatcher = null;
        }

        StopAdvertising();
        await DisconnectInternalAsync();
        _connectGate.Dispose();
        _controlPointGate.Dispose();
        _cts?.Dispose();
    }

    private sealed record DataSourceResult(
        Dictionary<byte, string>? NotificationAttributes,
        string? AppDisplayName);

    private sealed class PendingDataSourceRequest
    {
        public byte CommandId { get; }
        public uint ExpectedUid { get; }
        public int ExpectedAttributeCount { get; }
        public List<byte> Buffer { get; } = new(256);
        public TaskCompletionSource<DataSourceResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PendingDataSourceRequest(byte commandId, uint expectedUid, int expectedAttributeCount)
        {
            CommandId = commandId;
            ExpectedUid = expectedUid;
            ExpectedAttributeCount = expectedAttributeCount;
        }
    }
}
