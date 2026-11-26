using System.Runtime.InteropServices.WindowsRuntime;
using JoyCon2.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace JoyCon2Connect.Services;

/// <summary>One connected controller: GATT setup, the initialisation handshake, command
/// round-trips, input reports, rumble and keep-alive.</summary>
public sealed class ControllerLink : IDisposable
{
    public ulong Address { get; }
    public ControllerModel Model { get; private set; }
    public bool AdvertisedPairingMode { get; }
    public DeviceInfo? Info { get; private set; }
    public StickCalibration? Stick1 { get; private set; }
    public StickCalibration? Stick2 { get; private set; }
    public double ReportRate { get; private set; }
    public bool LowLatency { get; private set; }
    public string Serial => Info?.SerialNumber ?? Address.ToString("X12");

    public event Action<ControllerLink, InputReport>? Report;
    public event Action<ControllerLink, string>? Lost;
    public event Action<string>? Log;

    private BluetoothLEDevice? _device;
    private GattSession? _session;
    private IDisposable? _connectionParameters;
    private GattCharacteristic? _input, _write, _response, _vibration;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private TaskCompletionSource<CommandResponse?>? _pending;
    private (byte Id, byte Sub) _pendingKey;
    private Timer? _tick;
    private int _disposed;

    private byte _ledMask = 0x01;
    private long _lastWriteTicks;
    private double _rumbleLow, _rumbleHigh;
    private long _rumbleUpdatedTicks;
    private bool _rumbleWasActive;
    private byte _rumbleSequence;
    private int _rumbleBusy;

    private int _reportsInWindow;
    private long _windowStartTicks = Environment.TickCount64;

    public ControllerLink(ulong address, ControllerModel model, bool pairingMode)
    {
        Address = address;
        Model = model;
        AdvertisedPairingMode = pairingMode;
    }

    public async Task<bool> ConnectAsync(byte[]? bondHostLE, byte ledMask)
    {
        _ledMask = ledMask;
        _device = await BluetoothLEDevice.FromBluetoothAddressAsync(Address);
        if (_device is null) { Log?.Invoke("périphérique introuvable"); return false; }
        _device.ConnectionStatusChanged += OnConnectionStatusChanged;

        // Keep the link up even when Windows thinks nobody uses it.
        _session = await GattSession.FromDeviceIdAsync(_device.BluetoothDeviceId);
        _session.MaintainConnection = true;

        GattDeviceService? service = null;
        for (int attempt = 0; attempt < 4 && service is null; attempt++)
        {
            var mode = attempt < 2 ? BluetoothCacheMode.Uncached : BluetoothCacheMode.Cached;
            var services = await _device.GetGattServicesForUuidAsync(Switch2Gatt.HidService, mode);
            if (services.Status == GattCommunicationStatus.Success && services.Services.Count > 0) service = services.Services[0];
            else await Task.Delay(400);
        }
        if (service is null) { Log?.Invoke("service GATT Nintendo introuvable"); return false; }

        var chars = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
        if (chars.Status != GattCommunicationStatus.Success) { Log?.Invoke("caractéristiques illisibles"); return false; }
        GattCharacteristic? Find(Guid id) => chars.Characteristics.FirstOrDefault(c => c.Uuid == id);
        _input = Find(Switch2Gatt.InputReport);
        _write = Find(Switch2Gatt.CommandWrite);
        _response = Find(Switch2Gatt.CommandResponse);
        if (_input is null || _write is null || _response is null) { Log?.Invoke("caractéristiques manquantes"); return false; }

        RequestLowLatency();

        _response.ValueChanged += OnResponse;
        if (await _response.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify) != GattCommunicationStatus.Success)
        {
            Log?.Invoke("abonnement aux réponses refusé");
            return false;
        }

        await HandshakeAsync(bondHostLE);
        _vibration = Find(Model.VibrationCharacteristic());

        _input.ValueChanged += OnInput;
        if (await _input.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify) != GattCommunicationStatus.Success)
        {
            Log?.Invoke("abonnement aux rapports refusé");
            return false;
        }
        _tick = new Timer(_ => OnTick(), null, 15, 15);
        return true;
    }

    /// <summary>Windows defaults to a 60 ms connection interval (~16 reports/s). Windows 11 lets us ask for more.</summary>
    private void RequestLowLatency()
    {
        if (_device is null) return;
        try
        {
            if (Windows.Foundation.Metadata.ApiInformation.IsMethodPresent(
                    "Windows.Devices.Bluetooth.BluetoothLEDevice", "RequestPreferredConnectionParameters"))
            {
                _connectionParameters = _device.RequestPreferredConnectionParameters(
                    BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
                LowLatency = true;
            }
        }
        catch (Exception e) { Log?.Invoke($"paramètres de connexion refusés : {e.Message}"); }
    }

    private async Task HandshakeAsync(byte[]? bondHostLE)
    {
        var info = await ReadMemoryAsync(Switch2Memory.DeviceInfo, 0x40);
        if (info is not null && DeviceInfo.Parse(info) is { } parsed)
        {
            Info = parsed;
            if (parsed.Model is { } m) Model = m;
        }
        Stick1 = await ReadStickAsync(Switch2Memory.UserStick1, Switch2Memory.FactoryStick1);
        if (Model is ControllerModel.ProController or ControllerModel.GameCube)
            Stick2 = await ReadStickAsync(Switch2Memory.UserStick2, Switch2Memory.FactoryStick2);

        byte flags = Model.FeatureFlags();
        await SendAsync(Switch2Command.PlayerLeds(_ledMask));
        await SendAsync(Switch2Command.FeatureMask(flags));
        await SendAsync(Switch2Command.FeatureEnable(flags));
        if (AdvertisedPairingMode && bondHostLE is not null)
        {
            if (await SendAsync(Switch2Command.PairSetAddress(bondHostLE)) is not null)
            {
                await SendAsync(Switch2Command.PairKey());
                await SendAsync(Switch2Command.PairChallenge());
                var done = await SendAsync(Switch2Command.PairFinish());
                Log?.Invoke($"appairée à ce PC ({(done is null ? "sans réponse" : "ok")})");
            }
        }
        Post(Switch2Command.VibrationSample(0x03));
    }

    private async Task<StickCalibration?> ReadStickAsync(uint user, uint factory)
    {
        var u = await ReadMemoryAsync(user, 0x0B);
        if (u is not null && StickCalibration.ParseUserBlock(u) is { } cal) return cal;
        var f = await ReadMemoryAsync(factory, 0x09);
        return f is null ? null : StickCalibration.Parse(f);
    }

    /// <summary>Memory read with transport 0x01, retried with 0x00 (sources disagree on which answers).</summary>
    private async Task<byte[]?> ReadMemoryAsync(uint address, byte length)
    {
        foreach (var transport in new[] { Switch2Command.TransportBle, Switch2Command.TransportUsb })
        {
            var r = await SendAsync(Switch2Command.MemoryRead(address, length, transport), 600);
            if (r?.MemoryRead is { } read && read.Address == address) return read.Bytes;
        }
        return null;
    }

    /// <summary>Serialised command round-trip, matched on id + subcommand.</summary>
    public async Task<CommandResponse?> SendAsync(byte[] frame, int timeoutMs = 1000)
    {
        if (_write is null) return null;
        await _commandGate.WaitAsync();
        try
        {
            var tcs = new TaskCompletionSource<CommandResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingKey = (frame[0], frame[3]);
            _pending = tcs;
            await WriteAsync(_write, frame);
            var finished = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            _pending = null;
            return finished == tcs.Task ? tcs.Task.Result : null;
        }
        catch { return null; }
        finally { _commandGate.Release(); }
    }

    /// <summary>Fire-and-forget command outside the round-trip slot.</summary>
    private void Post(byte[] frame)
    {
        if (_write is not null) _ = WriteAsync(_write, frame);
    }

    private async Task WriteAsync(GattCharacteristic c, byte[] data)
    {
        Interlocked.Exchange(ref _lastWriteTicks, Environment.TickCount64);
        try { await c.WriteValueAsync(data.AsBuffer(), GattWriteOption.WriteWithoutResponse); }
        catch { /* link is going away; ConnectionStatusChanged reports it */ }
    }

    private void OnResponse(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var r = CommandResponse.Parse(args.CharacteristicValue.ToArray());
        if (r is not null && _pending is { } p && r.Id == _pendingKey.Id && r.Subcommand == _pendingKey.Sub)
            p.TrySetResult(r);
    }

    private void OnInput(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var report = InputReport.Parse(args.CharacteristicValue.ToArray());
        if (report is null) return;
        _reportsInWindow++;
        long now = Environment.TickCount64;
        if (now - _windowStartTicks >= 1000)
        {
            ReportRate = _reportsInWindow * 1000.0 / (now - _windowStartTicks);
            _reportsInWindow = 0;
            _windowStartTicks = now;
        }
        Report?.Invoke(this, report);
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected) Lost?.Invoke(this, "déconnectée");
    }

    // MARK: Feedback

    public void SetPlayerLed(byte mask)
    {
        _ledMask = mask;
        Post(Switch2Command.PlayerLeds(mask));
    }

    public void Identify()
    {
        Post(Switch2Command.VibrationSample(0x05));
        Post(Switch2Command.PlayerLeds((byte)(0xF0 | _ledMask)));
        _ = Task.Delay(1500).ContinueWith(_ => Post(Switch2Command.PlayerLeds(_ledMask)));
    }

    public void SetRumble(double low, double high)
    {
        _rumbleLow = low;
        _rumbleHigh = high;
        Interlocked.Exchange(ref _rumbleUpdatedTicks, Environment.TickCount64);
    }

    private void OnTick()
    {
        long now = Environment.TickCount64;
        // A rumble request not refreshed for 3 s is dropped so a crashed game can't leave motors on.
        if (now - Interlocked.Read(ref _rumbleUpdatedTicks) > 3000) { _rumbleLow = 0; _rumbleHigh = 0; }
        bool active = _rumbleLow > 0.01 || _rumbleHigh > 0.01;
        if ((active || _rumbleWasActive) && _vibration is not null)
        {
            // Skip a frame rather than queue writes behind a slow link.
            if (Interlocked.Exchange(ref _rumbleBusy, 1) == 0)
            {
                var packet = HDRumble.Packet(_rumbleSequence++, active ? _rumbleLow : 0, active ? _rumbleHigh : 0, Model);
                _ = WriteAsync(_vibration, packet).ContinueWith(_ => Interlocked.Exchange(ref _rumbleBusy, 0));
            }
            _rumbleWasActive = active;
            return;
        }
        // Keep-alive: the controller (and macOS) drop links that the host never writes to.
        if (now - Interlocked.Read(ref _lastWriteTicks) >= 1000 && _commandGate.CurrentCount == 1)
            Post(Switch2Command.PlayerLeds(_ledMask));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _tick?.Dispose();
        if (_input is not null) _input.ValueChanged -= OnInput;
        if (_response is not null) _response.ValueChanged -= OnResponse;
        if (_device is not null) _device.ConnectionStatusChanged -= OnConnectionStatusChanged;
        _connectionParameters?.Dispose();
        _session?.Dispose();
        _device?.Dispose();
    }
}
