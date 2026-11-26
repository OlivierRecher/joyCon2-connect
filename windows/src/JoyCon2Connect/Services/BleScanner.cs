using System.Runtime.InteropServices.WindowsRuntime;
using JoyCon2.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Radios;

namespace JoyCon2Connect.Services;

/// <summary>Watches BLE advertisements for Nintendo manufacturer data. Switch 2 controllers
/// carry no service UUID, so this is the only way to find them.</summary>
public sealed class BleScanner : IDisposable
{
    private readonly BluetoothLEAdvertisementWatcher _watcher = new() { ScanningMode = BluetoothLEScanningMode.Active };

    public event Action<ulong, Switch2Advertisement>? Found;
    public event Action<string>? StatusChanged;

    /// <summary>Host adapter address as big-endian bytes (as the controller reports it).</summary>
    public byte[]? HostAddressBE { get; private set; }
    public byte[]? HostAddressLE { get; private set; }
    public bool SupportsLowLatency { get; private set; }

    public async Task<bool> StartAsync()
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is null || !adapter.IsLowEnergySupported)
        {
            StatusChanged?.Invoke("Aucun adaptateur Bluetooth LE détecté");
            return false;
        }
        HostAddressLE = Switch2Command.HostAddressLE(adapter.BluetoothAddress);
        HostAddressBE = HostAddressLE.Reverse().ToArray();
        SupportsLowLatency = Windows.Foundation.Metadata.ApiInformation.IsMethodPresent(
            "Windows.Devices.Bluetooth.BluetoothLEDevice", "RequestPreferredConnectionParameters");

        var radio = await adapter.GetRadioAsync();
        if (radio is not null)
        {
            radio.StateChanged += (r, _) => StatusChanged?.Invoke(r.State == RadioState.On ? "Prêt" : "Bluetooth désactivé");
            if (radio.State != RadioState.On) StatusChanged?.Invoke("Bluetooth désactivé");
        }

        _watcher.Received += OnReceived;
        _watcher.Stopped += (_, e) =>
        {
            if (e.Error != BluetoothError.Success) StatusChanged?.Invoke($"Scan interrompu ({e.Error})");
        };
        _watcher.Start();
        StatusChanged?.Invoke("Prêt");
        return true;
    }

    /// <summary>The watcher stops when the radio is switched off; restart it when it comes back.</summary>
    public void EnsureRunning()
    {
        if (_watcher.Status is BluetoothLEAdvertisementWatcherStatus.Stopped or BluetoothLEAdvertisementWatcherStatus.Aborted)
        {
            try { _watcher.Start(); } catch { /* radio still off */ }
        }
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        foreach (var m in args.Advertisement.ManufacturerData)
        {
            if (m.CompanyId != ControllerModels.CompanyId) continue;
            var adv = Switch2Advertisement.Parse(m.Data.ToArray());
            if (adv is not null) Found?.Invoke(args.BluetoothAddress, adv);
        }
    }

    public void Dispose()
    {
        _watcher.Received -= OnReceived;
        try { _watcher.Stop(); } catch { }
    }
}
