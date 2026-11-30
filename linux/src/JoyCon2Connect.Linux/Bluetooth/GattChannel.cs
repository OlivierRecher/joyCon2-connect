using JoyCon2Connect.Linux.Native;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace JoyCon2Connect.Linux.Bluetooth;

/// <summary>One GATT characteristic. Prefers the sockets BlueZ hands out (AcquireWrite /
/// AcquireNotify): one datagram per value, no D-Bus message per input report. Falls back to
/// WriteValue / StartNotify when BlueZ refuses (older versions, characteristic flags).</summary>
public sealed class GattChannel : IDisposable
{
    public string Path { get; }
    public bool UsesSocket => _writeFd is not null || _notifyFd is not null;

    private readonly BlueZClient _bluez;
    private SafeFileHandle? _writeFd;
    private SafeFileHandle? _notifyFd;
    private Thread? _reader;
    private Action<byte[]>? _onValue;
    private Action<string>? _onClosed;
    private bool _dbusNotify;
    private volatile bool _closing;

    public GattChannel(BlueZClient bluez, string path)
    {
        _bluez = bluez;
        Path = path;
    }

    // MARK: Write

    public async Task OpenWriteAsync()
    {
        try { (_writeFd, _) = await _bluez.AcquireAsync(Path, "AcquireWrite"); }
        catch (DBusErrorReplyException) { _writeFd = null; /* WriteValue fallback */ }
    }

    /// <summary>Write without response. Retries briefly when the socket buffer is full (commands);
    /// <paramref name="dropIfBusy"/> skips instead (rumble frames, superseded 12 ms later anyway).</summary>
    public bool Write(byte[] data, bool dropIfBusy = false)
    {
        if (_closing) return false;
        if (_writeFd is { } fd)
        {
            // The reference keeps the fd number from being closed (and reused) mid-write.
            bool added = false;
            try
            {
                fd.DangerousAddRef(ref added);
                int raw = (int)fd.DangerousGetHandle();
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    if (Libc.TryWrite(raw, data, out int errno)) return true;
                    if (errno != Libc.EAGAIN || dropIfBusy) return false;
                    Thread.Sleep(2);
                }
                return false;
            }
            catch (ObjectDisposedException) { return false; }
            finally { if (added) fd.DangerousRelease(); }
        }
        _ = WriteFallback(data);
        return true;
    }

    private async Task WriteFallback(byte[] data)
    {
        try { await _bluez.WriteValueAsync(Path, data, withoutResponse: true); }
        catch { /* link going away: the device's Connected property reports it */ }
    }

    // MARK: Notify

    public async Task StartNotifyAsync(Action<byte[]> onValue, Action<string> onClosed, string threadName)
    {
        _onValue = onValue;
        _onClosed = onClosed;
        try
        {
            (_notifyFd, _) = await _bluez.AcquireAsync(Path, "AcquireNotify");
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = threadName, Priority = ThreadPriority.Highest };
            _reader.Start();
            return;
        }
        catch (DBusErrorReplyException) { _notifyFd = null; }

        _dbusNotify = true;
        _bluez.PropertiesChanged += OnPropertiesChanged;
        await _bluez.CallAsync(Path, BlueZNames.GattCharacteristic, "StartNotify");
    }

    private void ReadLoop()
    {
        var fd = _notifyFd!;
        // Held until the loop ends: Dispose() cannot close (and the kernel cannot reuse) the fd
        // number while this thread may still poll it.
        bool added = false;
        fd.DangerousAddRef(ref added);
        try
        {
            int raw = (int)fd.DangerousGetHandle();
            var buffer = new byte[512];
            while (!_closing)
            {
                int n = Libc.ReadWithTimeout(raw, buffer, 250);
                if (n == 0) continue;
                if (n < 0)
                {
                    if (!_closing) _onClosed?.Invoke("canal de notification fermé");
                    return;
                }
                try { _onValue?.Invoke(buffer[..n]); }
                catch { /* a faulty consumer must not end the read loop */ }
            }
        }
        finally { if (added) fd.DangerousRelease(); }
    }

    private void OnPropertiesChanged(string path, string iface, Dictionary<string, VariantValue> changed)
    {
        if (path != Path || iface != BlueZNames.GattCharacteristic) return;
        if (changed.TryGet("Value", out var v) && v.Type == VariantValueType.Array) _onValue?.Invoke(v.GetArray<byte>());
    }

    public void Dispose()
    {
        _closing = true;
        if (_dbusNotify)
        {
            _bluez.PropertiesChanged -= OnPropertiesChanged;
            _ = _bluez.CallAsync(Path, BlueZNames.GattCharacteristic, "StopNotify").ContinueWith(_ => { });
        }
        // Closing the fds is how BlueZ learns we are done (it disables notifications itself).
        _notifyFd?.Dispose();
        _writeFd?.Dispose();
        if (_reader is not null && _reader != Thread.CurrentThread) _reader.Join(500);
    }
}
