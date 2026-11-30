using JoyCon2.Core;
using Tmds.DBus.Protocol;

namespace JoyCon2Connect.Linux.Bluetooth;

/// <summary>One connected controller over BlueZ: LE connection, GATT lookup, the initialisation
/// handshake (docs/PROTOCOL.md), command round-trips, input reports, rumble and keep-alive.
/// Mirrors windows/src/JoyCon2Connect/Services/ControllerLink.cs.</summary>
public sealed class ControllerLink : IDisposable
{
    /// <summary>Switch 2 controllers stream reports continuously; this long without one means the
    /// link is dead even if BlueZ still calls it connected (typically right after a resume).</summary>
    public const int SilenceTimeoutMs = 3000;

    public ulong Address { get; }
    public string DevicePath { get; }
    public ControllerModel Model { get; private set; }
    public bool AdvertisedPairingMode { get; }
    public DeviceInfo? Info { get; private set; }
    public StickCalibration? Stick1 { get; private set; }
    public StickCalibration? Stick2 { get; private set; }
    public double ReportRate { get; private set; }
    public bool UsesSockets => _input?.UsesSocket == true && _write?.UsesSocket == true;
    /// <summary>The link died; <see cref="Lost"/> has been (or is being) raised.</summary>
    public bool IsLost => Volatile.Read(ref _lost) == 1;
    public string Serial => Info?.SerialNumber ?? Address.ToString("X12");

    public event Action<ControllerLink, InputReport>? Report;
    public event Action<ControllerLink, string>? Lost;
    public event Action<string>? Log;

    private readonly BlueZClient _bluez;
    private GattChannel? _input, _write, _response, _vibration;
    private Dictionary<Guid, string> _characteristics = [];
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private TaskCompletionSource<CommandResponse?>? _pending;
    private (byte Id, byte Sub) _pendingKey;
    private Timer? _tick;
    private int _disposed, _lost;
    private volatile bool _ready;

    private byte _ledMask = 0x01;
    private long _lastWriteTicks;
    private long _lastReportTicks;
    private double _rumbleLow, _rumbleHigh;
    private long _rumbleUpdatedTicks;
    private bool _rumbleWasActive;
    private byte _rumbleSequence;
    private int _tickBusy;

    private int _reportsInWindow;
    private long _windowStartTicks = Environment.TickCount64;

    public ControllerLink(BlueZClient bluez, string devicePath, ulong address, ControllerModel model, bool pairingMode)
    {
        _bluez = bluez;
        DevicePath = devicePath;
        Address = address;
        Model = model;
        AdvertisedPairingMode = pairingMode;
    }

    public async Task<bool> ConnectAsync(byte[]? bondHostLE, byte ledMask)
    {
        _ledMask = ledMask;
        _bluez.PropertiesChanged += OnPropertiesChanged;
        _bluez.InterfacesRemoved += OnInterfacesRemoved;
        try
        {
            if (!await ConnectDeviceAsync()) return false;
            if (!await OpenChannelsAsync()) { await DisconnectDeviceAsync(); return false; }
            await HandshakeAsync(bondHostLE);
            if (Volatile.Read(ref _lost) == 1) { Log?.Invoke("perdue pendant l'initialisation"); return false; }
            _lastReportTicks = Environment.TickCount64;
            await _input!.StartNotifyAsync(OnInput, reason => OnLinkLost(reason), $"ble-{Address:X12}");
            _ready = true;
            _tick = new Timer(_ => OnTick(), null, 15, 15);
            if (!UsesSockets) Log?.Invoke("BlueZ sans sockets GATT : rapports via D-Bus (latence plus élevée)");
            return true;
        }
        catch (DBusErrorReplyException e)
        {
            Log?.Invoke($"échec : {Describe(e)}");
            await DisconnectDeviceAsync();
            return false;
        }
    }

    /// <summary>LE connection without pairing (the controller drops SMP), then GATT discovery.</summary>
    private async Task<bool> ConnectDeviceAsync()
    {
        try
        {
            await _bluez.CallAsync(DevicePath, BlueZNames.Device, "Connect").WaitAsync(TimeSpan.FromSeconds(12));
        }
        catch (TimeoutException)
        {
            Log?.Invoke("délai de connexion dépassé");
            await DisconnectDeviceAsync();
            return false;
        }
        catch (DBusErrorReplyException e)
        {
            Log?.Invoke($"connexion impossible : {Describe(e)}");
            return false;
        }

        for (int i = 0; i < 100; i++)
        {
            try
            {
                var resolved = await _bluez.GetPropertyAsync(DevicePath, BlueZNames.Device, "ServicesResolved");
                if (BlueZValues.Unwrap(resolved).GetBool()) return true;
            }
            catch (DBusErrorReplyException) { return false; }
            await Task.Delay(100);
        }
        Log?.Invoke("services GATT non résolus");
        await DisconnectDeviceAsync();
        return false;
    }

    private async Task<bool> OpenChannelsAsync()
    {
        var objects = await _bluez.GetManagedObjectsAsync();
        string prefix = DevicePath + "/";
        string? service = objects
            .Where(o => o.Key.StartsWith(prefix, StringComparison.Ordinal) && o.Value.TryGetValue(BlueZNames.GattService, out var p)
                        && Guid.TryParse(p.String("UUID"), out var u) && u == Switch2Gatt.HidService)
            .Select(o => o.Key).FirstOrDefault();
        if (service is null) { Log?.Invoke("service GATT Nintendo introuvable"); return false; }

        var chars = new Dictionary<Guid, string>();
        foreach (var (path, ifaces) in objects)
        {
            if (!ifaces.TryGetValue(BlueZNames.GattCharacteristic, out var p) || p.String("Service") != service) continue;
            if (Guid.TryParse(p.String("UUID"), out var u)) chars[u] = path;
        }
        if (!chars.TryGetValue(Switch2Gatt.InputReport, out var input) || !chars.TryGetValue(Switch2Gatt.CommandWrite, out var write)
            || !chars.TryGetValue(Switch2Gatt.CommandResponse, out var response))
        {
            Log?.Invoke("caractéristiques manquantes");
            return false;
        }

        _input = new GattChannel(_bluez, input);
        _write = new GattChannel(_bluez, write);
        _response = new GattChannel(_bluez, response);
        // Replies must be subscribed before the first command.
        await _response.StartNotifyAsync(OnResponse, reason => OnLinkLost(reason), $"ble-cmd-{Address:X12}");
        await _write.OpenWriteAsync();
        _characteristics = chars;
        return true;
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
        if (_characteristics.TryGetValue(Model.VibrationCharacteristic(), out var vibration))
        {
            _vibration = new GattChannel(_bluez, vibration);
            await _vibration.OpenWriteAsync();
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
        if (_write is null || Volatile.Read(ref _lost) == 1) return null;
        await _commandGate.WaitAsync();
        try
        {
            var tcs = new TaskCompletionSource<CommandResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingKey = (frame[0], frame[3]);
            _pending = tcs;
            Write(_write, frame);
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
        if (_write is not null) Write(_write, frame);
    }

    private bool Write(GattChannel c, byte[] data, bool dropIfBusy = false)
    {
        Interlocked.Exchange(ref _lastWriteTicks, Environment.TickCount64);
        return c.Write(data, dropIfBusy);
    }

    private void OnResponse(byte[] value)
    {
        var r = CommandResponse.Parse(value);
        if (r is not null && _pending is { } p && r.Id == _pendingKey.Id && r.Subcommand == _pendingKey.Sub)
            p.TrySetResult(r);
    }

    private void OnInput(byte[] value)
    {
        var report = InputReport.Parse(value);
        if (report is null) return;
        long now = Environment.TickCount64;
        Volatile.Write(ref _lastReportTicks, now);
        _reportsInWindow++;
        if (now - _windowStartTicks >= 1000)
        {
            ReportRate = _reportsInWindow * 1000.0 / (now - _windowStartTicks);
            _reportsInWindow = 0;
            _windowStartTicks = now;
        }
        Report?.Invoke(this, report);
    }

    // MARK: Link state

    private void OnPropertiesChanged(string path, string iface, Dictionary<string, VariantValue> changed)
    {
        if (path == DevicePath && iface == BlueZNames.Device && changed.Bool("Connected") == false) OnLinkLost("déconnectée");
    }

    private void OnInterfacesRemoved(string path, string[] interfaces)
    {
        if (path == DevicePath || DevicePath.StartsWith(path + "/", StringComparison.Ordinal)) OnLinkLost("retirée par BlueZ");
    }

    private void OnLinkLost(string reason)
    {
        if (Volatile.Read(ref _disposed) == 1 || Interlocked.Exchange(ref _lost, 1) == 1) return;
        // Raised from D-Bus or reader threads: let the hub run elsewhere.
        if (_ready) ThreadPool.QueueUserWorkItem(_ => Lost?.Invoke(this, reason));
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
        if (Interlocked.Exchange(ref _tickBusy, 1) == 1) return;
        try { Tick(); }
        finally { Interlocked.Exchange(ref _tickBusy, 0); }
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        if (_ready && now - Volatile.Read(ref _lastReportTicks) > SilenceTimeoutMs)
        {
            OnLinkLost("plus aucun rapport");
            return;
        }
        // A rumble request not refreshed for 3 s is dropped so a crashed game can't leave motors on.
        if (now - Interlocked.Read(ref _rumbleUpdatedTicks) > 3000) { _rumbleLow = 0; _rumbleHigh = 0; }
        bool active = _rumbleLow > 0.01 || _rumbleHigh > 0.01;
        if ((active || _rumbleWasActive) && _vibration is not null)
        {
            var packet = HDRumble.Packet(_rumbleSequence++, active ? _rumbleLow : 0, active ? _rumbleHigh : 0, Model);
            // Skip a frame rather than queue writes behind a slow link.
            Write(_vibration, packet, dropIfBusy: true);
            _rumbleWasActive = active;
            return;
        }
        // Keep-alive: the controller drops links that the host never writes to.
        if (now - Interlocked.Read(ref _lastWriteTicks) >= 1000 && _commandGate.CurrentCount == 1)
            Post(Switch2Command.PlayerLeds(_ledMask));
    }

    // MARK: Teardown

    private async Task DisconnectDeviceAsync()
    {
        try { await _bluez.CallAsync(DevicePath, BlueZNames.Device, "Disconnect").WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { /* already gone */ }
    }

    private static string Describe(DBusErrorReplyException e) =>
        string.IsNullOrEmpty(e.ErrorMessage) ? e.ErrorName : e.ErrorMessage;

    /// <summary>Closes the GATT sockets and asks BlueZ to drop the link (the controller then sleeps,
    /// or reconnects when a button is pressed if it is bonded to this PC).</summary>
    public void Dispose() => _ = CloseAsync();

    /// <summary>Dispose, and a task that completes once BlueZ has dropped the link.</summary>
    public Task CloseAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return _closed ?? Task.CompletedTask;
        _ready = false;
        _tick?.Dispose();
        _bluez.PropertiesChanged -= OnPropertiesChanged;
        _bluez.InterfacesRemoved -= OnInterfacesRemoved;
        _input?.Dispose();
        _response?.Dispose();
        _vibration?.Dispose();
        _write?.Dispose();
        return _closed = DisconnectDeviceAsync();
    }

    private Task? _closed;
}
