using JoyCon2Connect.Linux.Bluetooth;
using Tmds.DBus.Protocol;

namespace JoyCon2Connect.Linux.Services;

/// <summary>Desktop notifications (org.freedesktop.Notifications on the session bus). Best effort:
/// without a session bus or a notification daemon, messages only go to the log.</summary>
public sealed class DesktopNotifier : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DBusConnection? _bus;
    private uint _lastId;
    private bool _unavailable;

    public async Task NotifyAsync(string summary, string body = "")
    {
        if (_unavailable) return;
        await _gate.WaitAsync();
        try
        {
            if (_bus is null)
            {
                var address = DBusAddress.Session;
                if (string.IsNullOrEmpty(address) && Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime)
                    address = $"unix:path={runtime}/bus";
                if (string.IsNullOrEmpty(address)) { _unavailable = true; return; }
                _bus = new DBusConnection(address);
                await _bus.ConnectAsync();
            }
            uint replaces = _lastId;
            _lastId = await _bus.CallMethodAsync(
                DBusCall.Build(_bus, "org.freedesktop.Notifications", "/org/freedesktop/Notifications", "org.freedesktop.Notifications",
                    "Notify", "susssasa{sv}i", (ref MessageWriter w) =>
                    {
                        w.WriteString("JoyCon2 Connect");
                        w.WriteUInt32(replaces);
                        w.WriteString("input-gaming");
                        w.WriteString(summary);
                        w.WriteString(body);
                        w.WriteArray(Array.Empty<string>());
                        w.WriteDictionary(new Dictionary<string, VariantValue> { ["category"] = "device.added", ["transient"] = true });
                        w.WriteInt32(4000);
                    }),
                static (m, _) => m.GetBodyReader().ReadUInt32());
        }
        catch (Exception e) when (e is DBusErrorReplyException or DBusConnectFailedException or DBusConnectionClosedException)
        {
            // No notification daemon (headless, minimal window manager): keep quiet from now on.
            if (e is DBusConnectFailedException) _unavailable = true;
            _bus?.Dispose();
            _bus = null;
        }
        finally { _gate.Release(); }
    }

    public void Dispose() => _bus?.Dispose();
}
