using System.Windows;
using JoyCon2Connect.Services;
using JoyCon2Connect.UI;

namespace JoyCon2Connect;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private BleScanner? _scanner;
    private DsuServer? _dsu;
    private ControllerHub? _hub;
    private TrayIcon? _tray;
    private MainWindow? _window;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _singleInstance = new Mutex(true, "JoyCon2Connect.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("JoyCon2 Connect est déjà lancé (icône près de l'horloge).", "JoyCon2 Connect");
            Shutdown();
            return;
        }

        var settings = AppSettings.Load();
        _scanner = new BleScanner();
        _dsu = new DsuServer();
        if (settings.DsuServer) _dsu.Start();
        _hub = new ControllerHub(_scanner, _dsu, settings);

        var vm = new MainViewModel(_hub, _scanner, _dsu, settings);
        _window = new MainWindow { DataContext = vm };
        _tray = new TrayIcon(ShowWindow, Quit);
        _hub.Notify += msg => _tray.ShowBalloon(msg);

        if (!e.Args.Contains("--minimized")) ShowWindow();
        await vm.StartAsync();
    }

    private void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void Quit()
    {
        _tray?.Dispose();
        _hub?.Dispose();
        _dsu?.Dispose();
        _scanner?.Dispose();
        Shutdown();
    }
}
