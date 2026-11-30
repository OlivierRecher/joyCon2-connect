using JoyCon2.Core;
using Tmds.DBus.Protocol;

namespace JoyCon2Connect.Linux.Bluetooth;

/// <summary>Keeps an LE discovery session running on the BlueZ adapter and reports Nintendo
/// advertisements. Switch 2 controllers carry no service UUID, so manufacturer data is the only
/// way to find them. Discovery is restarted whenever BlueZ drops it: adapter power cycle,
/// suspend/resume, bluetoothd restart, adapter unplugged and plugged back.</summary>
public sealed class BleScanner : IDisposable
{
    private readonly BlueZClient _bluez;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    /// <summary>Last Nintendo manufacturer data per device: an RSSI-only update is a repeat of it.</summary>
    private readonly Dictionary<string, byte[]> _nintendo = [];
    private string? _adapterPath;
    private bool _powered;
    private bool _discovering;
    private int _failures;

    public event Action<ulong, string, Switch2Advertisement>? Found;
    public event Action<string>? StatusChanged;
    public event Action<string>? Log;

    public string Status { get; private set; } = "Démarrage";
    public string? AdapterPath { get { lock (_gate) return _adapterPath; } }
    public string? AdapterAddress { get; private set; }
    /// <summary>Host adapter address as big-endian bytes (as the controller reports it).</summary>
    public byte[]? HostAddressBE { get; private set; }
    public byte[]? HostAddressLE { get; private set; }

    public BleScanner(BlueZClient bluez)
    {
        _bluez = bluez;
        _bluez.PropertiesChanged += OnPropertiesChanged;
        _bluez.InterfacesAdded += OnInterfacesAdded;
        _bluez.InterfacesRemoved += OnInterfacesRemoved;
        _bluez.ServiceChanged += OnServiceChanged;
    }

    public async Task StartAsync()
    {
        await RefreshAdapterAsync();
        await EnsureRunningAsync();
    }

    private void SetStatus(string status)
    {
        if (Status == status) return;
        Status = status;
        StatusChanged?.Invoke(status);
    }

    /// <summary>Picks the adapter (the current one if still present, else the first) and reads its state.</summary>
    private async Task RefreshAdapterAsync()
    {
        ManagedObjects objects;
        try { objects = await _bluez.GetManagedObjectsAsync(); }
        catch (Exception e) when (e is DBusErrorReplyException or DBusConnectionClosedException)
        {
            lock (_gate) { _adapterPath = null; _discovering = false; }
            SetStatus("BlueZ indisponible (bluetoothd arrêté ?)");
            return;
        }
        var adapters = objects.Where(o => o.Value.ContainsKey(BlueZNames.Adapter)).OrderBy(o => o.Key, StringComparer.Ordinal).ToList();
        string? current;
        lock (_gate) current = _adapterPath;
        var chosen = adapters.FirstOrDefault(a => a.Key == current);
        if (chosen.Key is null) chosen = adapters.FirstOrDefault();
        if (chosen.Key is null)
        {
            lock (_gate) { _adapterPath = null; _discovering = false; }
            SetStatus("Aucun adaptateur Bluetooth");
            return;
        }
        var props = chosen.Value[BlueZNames.Adapter];
        lock (_gate)
        {
            if (_adapterPath != chosen.Key) _discovering = false;
            _adapterPath = chosen.Key;
            _powered = props.Bool("Powered") == true;
        }
        if (props.String("Address") is { } address && Switch2Command.HostAddressLE(address) is { } le)
        {
            AdapterAddress = address;
            HostAddressLE = le;
            HostAddressBE = le.Reverse().ToArray();
        }
        if (!_powered) SetStatus("Bluetooth désactivé");
    }

    /// <summary>Starts discovery if it is not running. Called on every state change and by the hub's
    /// 5-second housekeeping, so a dropped session never stays dropped for long.</summary>
    public async Task EnsureRunningAsync()
    {
        if (!await _startGate.WaitAsync(0)) return;
        try
        {
            string? path;
            bool powered, discovering;
            lock (_gate) { path = _adapterPath; powered = _powered; discovering = _discovering; }
            if (path is null)
            {
                await RefreshAdapterAsync();
                lock (_gate) { path = _adapterPath; powered = _powered; discovering = _discovering; }
                if (path is null) return;
            }
            if (!powered) { SetStatus("Bluetooth désactivé"); return; }
            if (discovering) { SetStatus("Prêt"); return; }

            try
            {
                // Duplicates are needed: a waking controller only sends a short burst.
                await _bluez.CallAsync(path, BlueZNames.Adapter, "SetDiscoveryFilter", "a{sv}", (ref MessageWriter w) =>
                    w.WriteDictionary(new Dictionary<string, VariantValue>
                    {
                        ["Transport"] = "le",
                        ["DuplicateData"] = true,
                    }));
                await _bluez.CallAsync(path, BlueZNames.Adapter, "StartDiscovery");
                lock (_gate) _discovering = true;
                _failures = 0;
                SetStatus("Prêt");
                Log?.Invoke("recherche des manettes active");
            }
            catch (DBusErrorReplyException e) when (e.ErrorName == "org.bluez.Error.InProgress")
            {
                lock (_gate) _discovering = true;
                SetStatus("Prêt");
            }
            catch (DBusErrorReplyException e)
            {
                // NotReady right after a resume or power-on: the next housekeeping pass retries.
                if (++_failures is 1 or 10) Log?.Invoke($"recherche impossible : {e.ErrorMessage}");
                SetStatus("Recherche Bluetooth impossible");
            }
        }
        catch (DBusConnectionClosedException) { SetStatus("Bus système perdu"); }
        finally { _startGate.Release(); }
    }

    /// <summary>After a resume BlueZ has dropped discovery and the adapter may come back late.</summary>
    public void OnResume()
    {
        lock (_gate) _discovering = false;
        foreach (int delay in new[] { 500, 2000, 5000 })
            _ = Task.Delay(delay).ContinueWith(_ => EnsureRunningAsync());
    }

    // MARK: BlueZ signals (D-Bus reader thread: never block)

    private void OnPropertiesChanged(string path, string iface, Dictionary<string, VariantValue> changed)
    {
        if (iface == BlueZNames.Device)
        {
            if (changed.ContainsKey("ManufacturerData") || changed.ContainsKey("RSSI")) OnAdvertisement(path, changed);
            return;
        }
        if (iface != BlueZNames.Adapter) return;
        bool restart = false;
        lock (_gate)
        {
            if (path != _adapterPath) return;
            if (changed.Bool("Powered") is { } powered)
            {
                _powered = powered;
                if (!powered) _discovering = false;
                restart = powered;
            }
            // BlueZ ends every discovery session when the adapter resets (suspend, rfkill, power).
            if (changed.Bool("Discovering") == false && _discovering)
            {
                _discovering = false;
                restart = _powered;
            }
        }
        if (changed.Bool("Powered") == false) SetStatus("Bluetooth désactivé");
        if (restart) _ = Task.Delay(300).ContinueWith(_ => EnsureRunningAsync());
    }

    private void OnInterfacesAdded(string path, Dictionary<string, Dictionary<string, VariantValue>> interfaces)
    {
        if (interfaces.TryGetValue(BlueZNames.Device, out var device)) OnAdvertisement(path, device);
        else if (interfaces.ContainsKey(BlueZNames.Adapter)) _ = Task.Delay(300).ContinueWith(_ => EnsureRunningAsync());
    }

    private void OnInterfacesRemoved(string path, string[] interfaces)
    {
        if (interfaces.Contains(BlueZNames.Device)) lock (_gate) _nintendo.Remove(path);
        if (!interfaces.Contains(BlueZNames.Adapter)) return;
        lock (_gate)
        {
            if (path != _adapterPath) return;
            _adapterPath = null;
            _discovering = false;
        }
        SetStatus("Adaptateur Bluetooth retiré");
        _ = Task.Delay(300).ContinueWith(_ => EnsureRunningAsync());
    }

    private void OnServiceChanged(bool available)
    {
        lock (_gate)
        {
            _adapterPath = null;
            _discovering = false;
            _nintendo.Clear();
        }
        if (!available) { SetStatus("BlueZ indisponible (bluetoothd arrêté ?)"); return; }
        Log?.Invoke("bluetoothd redémarré");
        _ = Task.Delay(1000).ContinueWith(_ => EnsureRunningAsync());
    }

    /// <summary>JOYCON2_CONNECT_DEBUG=1 logs every manufacturer advertisement (once per device per 10 s):
    /// useful when a controller is not detected.</summary>
    private static readonly bool DebugAdverts = Environment.GetEnvironmentVariable("JOYCON2_CONNECT_DEBUG") == "1";
    private readonly Dictionary<string, long> _debugSeen = [];

    private void OnAdvertisement(string path, Dictionary<string, VariantValue> props)
    {
        if (DebugAdverts) DebugLog(path, props);
        byte[]? data = props.ManufacturerData(ControllerModels.CompanyId);
        lock (_gate)
        {
            if (_adapterPath is null || !path.StartsWith(_adapterPath + "/", StringComparison.Ordinal)) return;
            if (data is not null) _nintendo[path] = data;
            else if (!_nintendo.TryGetValue(path, out data)) return;
        }
        if (Switch2Advertisement.Parse(data) is not { } adv || BlueZValues.AddressFromPath(path) is not { } address) return;
        Found?.Invoke(address, path, adv);
    }

    private void DebugLog(string path, Dictionary<string, VariantValue> props)
    {
        var all = props.AllManufacturerData();
        if (all.Count == 0) return;
        long now = Environment.TickCount64;
        lock (_gate)
        {
            if (_debugSeen.TryGetValue(path, out var last) && now - last < 10_000) return;
            _debugSeen[path] = now;
        }
        foreach (var (company, payload) in all)
        {
            string parsed = company == ControllerModels.CompanyId
                ? Switch2Advertisement.Parse(payload) is { } a ? $" → {a.Model.DisplayName()}, {(a.IsPairingMode ? "appairage" : $"hôte {a.HostAddressString}")}" : " → Nintendo, non reconnu"
                : "";
            Log?.Invoke($"[debug] {path.Split('/').Last()} fabricant 0x{company:X4} {Hex.Of(payload)}{parsed}");
        }
    }

    public void Dispose()
    {
        _bluez.PropertiesChanged -= OnPropertiesChanged;
        _bluez.InterfacesAdded -= OnInterfacesAdded;
        _bluez.InterfacesRemoved -= OnInterfacesRemoved;
        _bluez.ServiceChanged -= OnServiceChanged;
        string? path;
        lock (_gate) path = _discovering ? _adapterPath : null;
        if (path is not null)
        {
            try { _bluez.CallAsync(path, BlueZNames.Adapter, "StopDiscovery").Wait(1000); } catch { }
        }
    }
}
