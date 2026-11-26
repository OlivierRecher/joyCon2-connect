using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JoyCon2.Core;
using JoyCon2Connect.Services;

namespace JoyCon2Connect.UI;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand(Action<object?> run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run(parameter);
}

public sealed class InverseVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class MainViewModel : Observable
{
    private readonly ControllerHub _hub;
    private readonly BleScanner _scanner;
    private readonly DsuServer _dsu;
    private readonly DispatcherTimer _refresh;
    private AppSettings _settings;
    private string _status = "Démarrage…";

    public ObservableCollection<PlayerViewModel> Players { get; } = [];
    public ObservableCollection<string> Log { get; } = [];

    public ICommand InstallViGEm { get; }
    public ICommand RetryViGEm { get; }

    public MainViewModel(ControllerHub hub, BleScanner scanner, DsuServer dsu, AppSettings settings)
    {
        _hub = hub;
        _scanner = scanner;
        _dsu = dsu;
        _settings = settings;
        InstallViGEm = new RelayCommand(_ => Process.Start(new ProcessStartInfo(
            "https://github.com/nefarius/ViGEmBus/releases/latest") { UseShellExecute = true }));
        RetryViGEm = new RelayCommand(_ => { VirtualPad.EnsureBus(); _hub.RetryVirtualPads(); Raise(nameof(ShowViGEmBanner)); });
        hub.Log += AddLog;
        scanner.StatusChanged += s => Application.Current.Dispatcher.BeginInvoke(() => Status = s);
        // The UI samples the hub at 25 Hz; the input path never waits for it.
        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) => Refresh(),
            Application.Current.Dispatcher);
    }

    public async Task StartAsync()
    {
        VirtualPad.EnsureBus();
        Raise(nameof(ShowViGEmBanner));
        if (!await _scanner.StartAsync()) Status = "Bluetooth LE indisponible";
        Raise(nameof(ShowWin10Banner));
        _refresh.Start();
    }

    private void AddLog(string line) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        Log.Add($"{DateTime.Now:HH:mm:ss}  {line}");
        while (Log.Count > 200) Log.RemoveAt(0);
    });

    private void Refresh()
    {
        var snap = _hub.Snapshot();
        foreach (var gone in Players.Where(p => snap.All(s => s.Index != p.Index)).ToList()) Players.Remove(gone);
        foreach (var s in snap)
        {
            var vm = Players.FirstOrDefault(p => p.Index == s.Index);
            if (vm is null)
            {
                vm = new PlayerViewModel(s.Index, _hub, this);
                int at = Players.TakeWhile(p => p.Index < s.Index).Count();
                Players.Insert(at, vm);
            }
            vm.Update(s, snap);
        }
        IsEmpty = Players.Count == 0;
        Raise(nameof(DsuStatus));
        Raise(nameof(PadStatus));
    }

    public string Status { get => _status; private set => Set(ref _status, value); }

    private bool _isEmpty = true;
    public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }

    public bool ShowViGEmBanner => _settings.VirtualGamepad && VirtualPad.State is VirtualPad.BusState.Missing or VirtualPad.BusState.Error;
    public bool ShowWin10Banner => _scanner.HostAddressLE is not null && !_scanner.SupportsLowLatency;

    public string DsuStatus => !_settings.DsuServer ? "désactivé" : _dsu.IsRunning ? "127.0.0.1:26760" : $"erreur : {_dsu.Error}";
    public string PadStatus => !_settings.VirtualGamepad ? "désactivée" : VirtualPad.State switch
    {
        VirtualPad.BusState.Ready => "Xbox 360 via ViGEmBus",
        VirtualPad.BusState.Missing => "ViGEmBus manquant",
        VirtualPad.BusState.Error => $"erreur : {VirtualPad.Error}",
        _ => "en attente",
    };

    // MARK: Settings (two-way bound)

    private void Apply(AppSettings s, [CallerMemberName] string? name = null)
    {
        _settings = s;
        s.Save();
        _hub.Settings = s;
        Raise(name);
        Raise(nameof(ShowViGEmBanner));
    }

    public bool AutoPairJoyCons { get => _settings.AutoPairJoyCons; set => Apply(_settings with { AutoPairJoyCons = value }); }
    public bool RememberControllers { get => _settings.RememberControllers; set => Apply(_settings with { RememberControllers = value }); }
    public bool VirtualGamepad { get => _settings.VirtualGamepad; set => Apply(_settings with { VirtualGamepad = value }); }
    public bool DsuServer { get => _settings.DsuServer; set => Apply(_settings with { DsuServer = value }); }
    public bool NintendoLayout { get => _settings.NintendoLayout; set => Apply(_settings with { NintendoLayout = value }); }
    public double DeadZone { get => _settings.DeadZone; set => Apply(_settings with { DeadZone = value }); }
    public double RumbleStrength { get => _settings.RumbleStrength; set => Apply(_settings with { RumbleStrength = value }); }
    public double MouseSensitivity { get => _settings.MouseSensitivity; set => Apply(_settings with { MouseSensitivity = value }); }

    public bool LaunchAtLogin
    {
        get => StartupRegistration.IsEnabled;
        set { StartupRegistration.IsEnabled = value; Raise(); }
    }

    public IEnumerable<PlayerViewModel> MergeCandidates(PlayerViewModel p) =>
        Players.Where(o => o != p && o.SingleJoyCon is { } m && p.SingleJoyCon is { } n && m != n);
}

public sealed class PlayerViewModel : Observable
{
    private readonly ControllerHub _hub;
    private readonly MainViewModel _main;

    public int Index { get; }
    public string Title => $"Joueur {Index + 1}";
    public ObservableCollection<MemberViewModel> Members { get; } = [];
    public ICommand Identify { get; }
    public ICommand Split { get; }
    public ICommand Merge { get; }

    public PlayerViewModel(int index, ControllerHub hub, MainViewModel main)
    {
        Index = index;
        _hub = hub;
        _main = main;
        Identify = new RelayCommand(_ => _hub.Identify(Index));
        Split = new RelayCommand(_ => _hub.Split(Index));
        Merge = new RelayCommand(_ =>
        {
            if (_main.MergeCandidates(this).FirstOrDefault() is { } other) _hub.Merge(Index, other.Index);
        });
    }

    private PadLayout _layout;
    private GamepadState _state;

    public ControllerModel? SingleJoyCon => Members.Count == 1 && Members[0].Model.IsJoyCon() ? Members[0].Model : null;

    public void Update(PlayerSnapshot s, IReadOnlyList<PlayerSnapshot> all)
    {
        if (_layout != s.Layout || Members.Count != s.Members.Count) { _layout = s.Layout; Raise(nameof(LayoutName)); Raise(nameof(CanSplit)); }
        foreach (var gone in Members.Where(m => s.Members.All(x => x.Address != m.Address)).ToList()) Members.Remove(gone);
        foreach (var m in s.Members)
        {
            var vm = Members.FirstOrDefault(x => x.Address == m.Address);
            if (vm is null) Members.Add(vm = new MemberViewModel(m.Address, m.Model, _hub));
            vm.Update(m);
        }
        Raise(nameof(CanMerge));
        if (!_state.Equals(s.State))
        {
            _state = s.State;
            Raise(nameof(LeftX)); Raise(nameof(LeftY)); Raise(nameof(RightX)); Raise(nameof(RightY));
            Raise(nameof(LeftTrigger)); Raise(nameof(RightTrigger)); Raise(nameof(Pressed));
        }
    }

    public string LayoutName => _layout switch
    {
        PadLayout.Dual => "Paire de Joy-Con",
        PadLayout.SingleLeft => "Joy-Con (G) à l'horizontale",
        PadLayout.SingleRight => "Joy-Con (D) à l'horizontale",
        _ => Members.FirstOrDefault()?.Name ?? "Manette",
    };

    public bool CanSplit => _layout == PadLayout.Dual;
    public bool CanMerge => _main.MergeCandidates(this).Any();

    public IReadOnlyList<bool> Leds
    {
        get
        {
            byte mask = Switch2Command.LedMask(Index);
            return Enumerable.Range(0, 4).Select(i => (mask & (1 << i)) != 0).ToList();
        }
    }

    public double LeftX => _state.LeftStick.X * 12;
    public double LeftY => -_state.LeftStick.Y * 12;
    public double RightX => _state.RightStick.X * 12;
    public double RightY => -_state.RightStick.Y * 12;
    public double LeftTrigger => _state.LeftTrigger * 30;
    public double RightTrigger => _state.RightTrigger * 30;

    public string Pressed
    {
        get
        {
            (PadButtons B, string N)[] names =
            [
                (PadButtons.South, "A"), (PadButtons.East, "B"), (PadButtons.West, "X"), (PadButtons.North, "Y"),
                (PadButtons.LB, "LB"), (PadButtons.RB, "RB"), (PadButtons.Back, "Back"), (PadButtons.Start, "Start"),
                (PadButtons.Guide, "Guide"), (PadButtons.Share, "Share"), (PadButtons.Up, "↑"), (PadButtons.Down, "↓"),
                (PadButtons.Left, "←"), (PadButtons.Right, "→"), (PadButtons.LS, "LS"), (PadButtons.RS, "RS"), (PadButtons.C, "C"),
            ];
            var on = names.Where(n => _state.Buttons.HasFlag(n.B)).Select(n => n.N).ToList();
            return on.Count == 0 ? "—" : string.Join(" ", on);
        }
    }
}

public sealed class MemberViewModel : Observable
{
    public ulong Address { get; }
    public ControllerModel Model { get; }
    public string Name => Model.DisplayName();
    public ICommand Disconnect { get; }
    public ICommand ToggleMouse { get; }
    public bool IsJoyCon => Model.IsJoyCon();

    public MemberViewModel(ulong address, ControllerModel model, ControllerHub hub)
    {
        Address = address;
        Model = model;
        Disconnect = new RelayCommand(_ => hub.Disconnect(Address));
        ToggleMouse = new RelayCommand(_ => hub.ToggleMouse(Address));
    }

    private MemberSnapshot? _s;

    public void Update(MemberSnapshot s)
    {
        if (s == _s) return;
        _s = s;
        Raise(nameof(Accent)); Raise(nameof(Battery)); Raise(nameof(Detail)); Raise(nameof(Connected)); Raise(nameof(MouseMode));
    }

    public bool Connected => _s?.Connected ?? false;
    public bool MouseMode => _s?.MouseMode ?? false;

    public Brush Accent
    {
        get
        {
            if (_s?.AccentHex is { Length: 6 } hex && hex != "ffffff" &&
                uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
                return new SolidColorBrush(Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v));
            return new SolidColorBrush(Model switch
            {
                ControllerModel.JoyConLeft => Color.FromRgb(0, 150, 230),
                ControllerModel.JoyConRight => Color.FromRgb(255, 90, 75),
                _ => Colors.Gray,
            });
        }
    }

    public string Battery => _s is null || !_s.Connected ? "Reconnexion…" : _s.Charging ? $"⚡ {_s.Battery} %" : $"{_s.Battery} %";

    public string Detail
    {
        get
        {
            if (_s is null || !_s.Connected) return "Appuyez sur un bouton ou SYNC";
            string rate = _s.ReportRate > 0 ? $"{Math.Round(_s.ReportRate)} Hz" : "…";
            string cal = _s.FactoryCalibrated ? "calibration d'usine" : "calibration auto";
            return _s.LowLatency ? $"{rate} · {cal}" : $"{rate} · {cal} · débit limité (Windows 10)";
        }
    }
}
