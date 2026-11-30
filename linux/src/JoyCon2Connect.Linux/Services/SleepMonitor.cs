using JoyCon2Connect.Linux.Bluetooth;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace JoyCon2Connect.Linux.Services;

/// <summary>Follows systemd-logind's PrepareForSleep signal. A "delay" inhibitor gives the app
/// time to disconnect controllers cleanly before the machine sleeps; after resume the scanner
/// restarts discovery, which BlueZ dropped with the adapter.</summary>
public sealed class SleepMonitor : IDisposable
{
    private const string Login = "org.freedesktop.login1";
    private const string ManagerPath = "/org/freedesktop/login1";
    private const string ManagerInterface = "org.freedesktop.login1.Manager";

    private readonly DBusConnection _bus;
    private readonly Func<Task> _beforeSleep;
    private readonly Action _afterResume;
    private IDisposable? _subscription;
    private SafeFileHandle? _inhibitor;

    public event Action<string>? Log;

    public SleepMonitor(DBusConnection systemBus, Func<Task> beforeSleep, Action afterResume)
    {
        _bus = systemBus;
        _beforeSleep = beforeSleep;
        _afterResume = afterResume;
    }

    public async Task StartAsync()
    {
        try
        {
            _subscription = await _bus.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Interface = ManagerInterface, Member = "PrepareForSleep", Path = ManagerPath },
                static (m, _) => m.GetBodyReader().ReadBool(),
                n => { if (n.HasValue) OnPrepareForSleep(n.Value); },
                emitOnCapturedContext: false);
            await TakeInhibitorAsync();
        }
        catch (Exception e)
        {
            // No logind (some containers, non-systemd distributions): resume is still caught by the
            // adapter power/discovery watchers, just without the clean disconnect.
            Log?.Invoke($"suivi de la mise en veille indisponible : {e.Message}");
        }
    }

    private async Task TakeInhibitorAsync()
    {
        if (_inhibitor is not null) return;
        try
        {
            _inhibitor = await _bus.CallMethodAsync(
                DBusCall.Build(_bus, Login, ManagerPath, ManagerInterface, "Inhibit", "ssss", (ref MessageWriter w) =>
                {
                    w.WriteString("sleep");
                    w.WriteString("JoyCon2 Connect");
                    w.WriteString("Déconnexion propre des manettes");
                    w.WriteString("delay");
                }),
                static (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()!);
        }
        catch (DBusErrorReplyException e) { Log?.Invoke($"verrou de mise en veille refusé : {e.ErrorMessage}"); }
    }

    private void OnPrepareForSleep(bool sleeping)
    {
        if (sleeping)
        {
            Log?.Invoke("mise en veille");
            // Off the D-Bus reader thread: the disconnections are D-Bus calls themselves.
            _ = Task.Run(async () =>
            {
                try { await _beforeSleep().WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (Exception e) { Log?.Invoke($"avant veille : {e.Message}"); }
                // Releasing the lock lets the system go to sleep now instead of after logind's timeout.
                _inhibitor?.Dispose();
                _inhibitor = null;
            });
        }
        else
        {
            Log?.Invoke("réveil");
            try { _afterResume(); } catch (Exception e) { Log?.Invoke($"au réveil : {e.Message}"); }
            _ = TakeInhibitorAsync();
        }
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        _inhibitor?.Dispose();
    }
}
