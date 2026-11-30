using System.Runtime.InteropServices;
using System.Text;
using JoyCon2.Core;
using JoyCon2Connect.Linux.Bluetooth;
using JoyCon2Connect.Linux.Control;
using JoyCon2Connect.Linux.Output;
using JoyCon2Connect.Linux.Services;

namespace JoyCon2Connect.Linux;

/// <summary>The background service: BlueZ scanner, controller hub, outputs, sleep handling and
/// the control socket. Meant to run as a systemd user service (packaging/joycon2-connect.service).</summary>
public sealed class Daemon
{
    private ControllerHub? _hub;
    private BleScanner? _scanner;
    private DsuServer? _dsu;
    private readonly DesktopNotifier _notifier = new();
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static Task<int> RunAsync() => new Daemon().RunInternalAsync();

    private async Task<int> RunInternalAsync()
    {
        AppLog.Write($"JoyCon2 Connect {Program.Version} — Linux");
        using var control = await ControlSocket.Server.TryStartAsync(HandleAsync);
        if (control is null)
        {
            Console.Error.WriteLine("JoyCon2 Connect est déjà lancé (voir « joycon2-connect status »).");
            return 1;
        }

        BlueZClient bluez;
        try { bluez = await BlueZClient.ConnectAsync(); }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Bus système D-Bus inaccessible : {e.Message}");
            return 1;
        }

        var settings = AppSettings.Load();
        _dsu = new DsuServer();
        if (settings.DsuServer)
        {
            _dsu.Start();
            if (_dsu.Error is { } dsuError) AppLog.Write($"serveur DSU : {dsuError}");
        }
        _scanner = new BleScanner(bluez);
        _scanner.Log += AppLog.Write;
        _scanner.StatusChanged += s => AppLog.Write($"Bluetooth : {s}");
        _hub = new ControllerHub(bluez, _scanner, _dsu, settings);
        _hub.Log += AppLog.Write;
        _hub.Notify += message =>
        {
            AppLog.Write(message);
            if (_hub.Settings.Notifications) _ = _notifier.NotifyAsync(message);
        };

        var sleep = new SleepMonitor(bluez.Bus, () => _hub.SuspendAsync(), () => { _hub.Resume(); _scanner.OnResume(); });
        sleep.Log += AppLog.Write;
        await sleep.StartAsync();
        await _scanner.StartAsync();
        if (UInputDeviceCheck() is { } uinputError) AppLog.Write($"manette virtuelle indisponible : {uinputError} (voir « joycon2-connect doctor »)");

        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        // If the system bus goes away (dbus restart), exit and let systemd start a fresh instance.
        _ = bluez.Bus.DisconnectedAsync().ContinueWith(t =>
        {
            if (_exit.TrySetResult(1)) AppLog.Write($"bus système perdu : {t.Result?.Message}");
        }, TaskScheduler.Default);

        int code = await _exit.Task;
        AppLog.Write("arrêt");
        sleep.Dispose();
        await _hub.ShutdownAsync();
        _scanner.Dispose();
        _dsu.Dispose();
        _notifier.Dispose();
        bluez.Dispose();
        return code;
    }

    private void Stop(PosixSignalContext context)
    {
        context.Cancel = true;
        _exit.TrySetResult(0);
    }

    private static string? UInputDeviceCheck() => Native.UInputDevice.CheckAccess();

    // MARK: Control socket

    private async Task<ControlSocket.Reply> HandleAsync(string[] args)
    {
        await Task.Yield();
        var hub = _hub;
        if (args.Length == 0) return new(1, "commande vide\n");
        if (args[0] == "ping") return new(0, "pong\n");
        if (hub is null || _scanner is null || _dsu is null) return new(1, "le service démarre, réessayez\n");
        var players = hub.Snapshot();
        static ControlSocket.Reply Ok(string text) => new(0, text + "\n");
        static ControlSocket.Reply Fail(string text) => new(1, text + "\n");

        switch (args[0])
        {
            case "status":
                return new(0, StatusText.Format(players, _scanner.Status, _scanner.AdapterAddress, PadStatus(hub), DsuStatus(hub)));

            case "identify" when args.Length == 2:
            {
                var (index, error) = StatusText.ResolvePlayer(players, args[1]);
                return index is { } i && hub.Identify(i) ? Ok($"joueur {i + 1} : la manette vibre et ses voyants clignotent") : Fail(error ?? "impossible");
            }
            case "split" when args.Length == 2:
            {
                var (index, error) = StatusText.ResolvePlayer(players, args[1]);
                if (index is not { } i) return Fail(error!);
                return hub.Split(i) ? Ok($"joueur {i + 1} séparé en deux manettes horizontales") : Fail($"le joueur {i + 1} n'est pas une paire de Joy-Con");
            }
            case "merge" when args.Length == 3:
            {
                var (a, ea) = StatusText.ResolvePlayer(players, args[1]);
                var (b, eb) = StatusText.ResolvePlayer(players, args[2]);
                if (a is not { } ia || b is not { } ib) return Fail(ea ?? eb!);
                return hub.Merge(ia, ib) ? Ok($"joueurs {ia + 1} et {ib + 1} associés") : Fail("il faut un Joy-Con (G) seul et un Joy-Con (D) seul");
            }
            case "mouse" when args.Length == 2:
            {
                var (address, error) = StatusText.ResolveMember(players, args[1]);
                if (address is not { } a) return Fail(error!);
                return hub.ToggleMouse(a) switch
                {
                    true => Ok("mode souris activé : posez le Joy-Con sur sa tranche (R/ZR ou L/ZL = clics, stick = défilement)"
                               + (hub.MouseError is { } me ? $"\nattention : {me}" : "")),
                    false => Ok("mode souris désactivé"),
                    null => Fail("le mode souris n'existe que sur les Joy-Con 2"),
                };
            }
            case "disconnect" when args.Length == 2:
            {
                if (args[1] == "all")
                {
                    foreach (var m in players.SelectMany(p => p.Members)) hub.Disconnect(m.Address);
                    return Ok("toutes les manettes sont déconnectées");
                }
                var (address, error) = StatusText.ResolveMember(players, args[1]);
                return address is { } a && hub.Disconnect(a) ? Ok("déconnectée") : Fail(error ?? "introuvable");
            }
            case "log":
                return new(0, string.Join('\n', AppLog.Recent()) + "\n");

            case "settings":
            {
                var s = hub.Settings;
                var o = new StringBuilder();
                foreach (var k in AppSettings.Keys) o.AppendLine($"{k.Name,-22} {k.Get(s),-6} {k.Description}");
                o.AppendLine($"\nFichier : {AppSettings.FilePath}");
                return new(0, o.ToString());
            }
            case "set" when args.Length == 3:
            {
                var key = AppSettings.Keys.FirstOrDefault(k => k.Name == args[1]);
                if (key is null) return Fail($"réglage inconnu « {args[1]} » (voir « joycon2-connect settings »)");
                if (key.Set(hub.Settings, args[2]) is not { } updated) return Fail($"valeur invalide pour {key.Name} : {key.Description}");
                hub.Settings = updated;
                updated.Save();
                string extra = key.Name == "dsu-server" && updated.DsuServer && _dsu.Error is { } de ? $"\nattention : {de}" : "";
                return Ok($"{key.Name} = {key.Get(updated)}{extra}");
            }
            case "reload":
                hub.Settings = AppSettings.Load();
                return Ok("réglages relus");
            default:
                return Fail($"commande inconnue ou arguments manquants : {string.Join(' ', args)} (voir « joycon2-connect --help »)");
        }
    }

    private static string PadStatus(ControllerHub hub)
    {
        if (!hub.Settings.VirtualGamepad) return "désactivée";
        return hub.PadError is { } e ? $"indisponible — {e}" : "Xbox 360 (uinput), une par joueur";
    }

    private string DsuStatus(ControllerHub hub)
    {
        if (!hub.Settings.DsuServer) return "désactivé";
        return _dsu?.IsRunning == true ? $"127.0.0.1:{Dsu.DefaultPort}" : $"arrêté — {_dsu?.Error}";
    }
}
