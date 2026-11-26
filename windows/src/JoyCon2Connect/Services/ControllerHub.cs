using JoyCon2.Core;

namespace JoyCon2Connect.Services;

/// <summary>A physical controller attached to a player; kept through short disconnections.</summary>
public sealed class Member(ControllerLink link)
{
    public ulong Address { get; } = link.Address;
    public ControllerModel Model { get; } = link.Model;
    public string Serial { get; } = link.Serial;
    public DeviceInfo? Info { get; } = link.Info;
    public ControllerLink? Link { get; set; } = link;
    public long? LostAt { get; set; }
    public AdaptiveStickCalibrator Stick1 { get; } = new(link.Stick1);
    public AdaptiveStickCalibrator Stick2 { get; } = new(link.Stick2);
    public GyroBiasCalibrator GyroBias { get; } = new();
    public OpticalMouseTracker Mouse { get; } = new();
    public bool MouseMode { get; set; }
    public CalibratedInput Input { get; set; }
    public int BatteryMillivolts { get; set; }
    public bool Charging { get; set; }
}

public sealed class Player(int index)
{
    public int Index { get; set; } = index;
    public List<Member> Members { get; } = [];
    public VirtualPad? Pad { get; set; }
    public GamepadState State { get; set; }

    public PadLayout Layout
    {
        get
        {
            bool l = Members.Any(m => m.Model == ControllerModel.JoyConLeft), r = Members.Any(m => m.Model == ControllerModel.JoyConRight);
            return (l, r) switch { (true, true) => PadLayout.Dual, (true, false) => PadLayout.SingleLeft, (false, true) => PadLayout.SingleRight, _ => PadLayout.Full };
        }
    }

    public Member? Find(ControllerModel m) => Members.FirstOrDefault(x => x.Model == m);

    public Member? MotionSource => Layout == PadLayout.Dual
        ? (Find(ControllerModel.JoyConRight)?.Link is not null ? Find(ControllerModel.JoyConRight) : Find(ControllerModel.JoyConLeft))
        : Members.FirstOrDefault();
}

public sealed record MemberSnapshot(ulong Address, ControllerModel Model, string? AccentHex, int Battery, bool Charging,
    double ReportRate, bool Connected, bool MouseMode, bool FactoryCalibrated, bool LowLatency);

public sealed record PlayerSnapshot(int Index, PadLayout Layout, IReadOnlyList<MemberSnapshot> Members, GamepadState State, bool HasPad);

/// <summary>Owns players and routes every report to the outputs. Thread-safe through one lock:
/// WinRT raises GATT notifications on pool threads.</summary>
public sealed class ControllerHub : IDisposable
{
    private const int MaxPlayers = 8;
    private const long ReturnWindowMs = 120_000;

    private readonly object _gate = new();
    private readonly BleScanner _scanner;
    private readonly DsuServer _dsu;
    private readonly MouseDriver _mouse = new();
    private readonly List<Player> _players = [];
    private readonly Dictionary<ulong, (Player Player, Member Member)> _byAddress = [];
    private readonly HashSet<ulong> _connecting = [];
    private readonly Dictionary<ulong, long> _lastAttempt = [];
    private readonly Timer _housekeeping;
    private AppSettings _settings;

    public event Action<string>? Log;
    public event Action<string>? Notify;

    public ControllerHub(BleScanner scanner, DsuServer dsu, AppSettings settings)
    {
        _scanner = scanner;
        _dsu = dsu;
        _settings = settings;
        scanner.Found += OnFound;
        _housekeeping = new Timer(_ => Housekeeping(), null, 5000, 5000);
    }

    public AppSettings Settings
    {
        get { lock (_gate) return _settings; }
        set
        {
            lock (_gate)
            {
                var old = _settings;
                _settings = value;
                if (value.VirtualGamepad != old.VirtualGamepad)
                    foreach (var p in _players)
                    {
                        if (value.VirtualGamepad) EnsurePad(p);
                        else { p.Pad?.Dispose(); p.Pad = null; }
                    }
                if (value.DsuServer != old.DsuServer)
                {
                    if (value.DsuServer) _dsu.Start(); else _dsu.Stop();
                }
            }
        }
    }

    // MARK: Connection policy

    private void OnFound(ulong address, Switch2Advertisement adv)
    {
        lock (_gate)
        {
            if (_byAddress.TryGetValue(address, out var known) && known.Member.Link is not null) return;
            if (_connecting.Contains(address)) return;
            long now = Environment.TickCount64;
            if (_lastAttempt.TryGetValue(address, out var last) && now - last < 2000) return;
            bool wanted = adv.IsPairingMode                               // SYNC held: explicit intent
                || adv.IsBondedTo(_scanner.HostAddressBE)                 // button press on a controller bonded to us
                || (_byAddress.ContainsKey(address) && !adv.IsWakeConsole); // known this session
            if (!wanted) return;
            _lastAttempt[address] = now;
            _connecting.Add(address);
        }
        _ = ConnectAsync(address, adv);
    }

    private async Task ConnectAsync(ulong address, Switch2Advertisement adv)
    {
        var link = new ControllerLink(address, adv.Model, adv.IsPairingMode);
        link.Log += m => Log?.Invoke($"{adv.Model.DisplayName()} : {m}");
        Log?.Invoke($"connexion à {adv.Model.DisplayName()} ({(adv.IsPairingMode ? "appairage" : "réveil")})");
        bool ok;
        byte led;
        byte[]? bond;
        lock (_gate)
        {
            led = Switch2Command.LedMask(NextFreeIndex());
            bond = _settings.RememberControllers ? _scanner.HostAddressLE : null;
        }
        try { ok = await link.ConnectAsync(bond, led); }
        catch (Exception e) { Log?.Invoke($"échec : {e.Message}"); ok = false; }
        lock (_gate) _connecting.Remove(address);
        if (!ok) { link.Dispose(); return; }
        link.Report += OnReport;
        link.Lost += OnLost;
        lock (_gate) Ready(link);
    }

    private void Ready(ControllerLink link)
    {
        if (_byAddress.TryGetValue(link.Address, out var existing))
        {
            existing.Member.Link = link;
            existing.Member.LostAt = null;
            link.SetPlayerLed(LedFor(existing.Player));
            Notify?.Invoke($"{link.Model.DisplayName()} reconnectée — joueur {existing.Player.Index + 1}");
            return;
        }
        var member = new Member(link);
        Player player;
        if (_settings.AutoPairJoyCons && JoyConPartner(link.Model) is { } partner) player = partner;
        else
        {
            player = new Player(NextFreeIndex());
            _players.Add(player);
            _players.Sort((a, b) => a.Index.CompareTo(b.Index));
        }
        player.Members.Add(member);
        _byAddress[link.Address] = (player, member);
        EnsurePad(player);
        RefreshLeds(player);
        Notify?.Invoke($"{link.Model.DisplayName()} connectée — joueur {player.Index + 1}");
        if (!link.LowLatency) Log?.Invoke("Windows 10 : débit limité (~16 rapports/s). Windows 11 recommandé.");
    }

    private Player? JoyConPartner(ControllerModel model)
    {
        if (!model.IsJoyCon()) return null;
        var opposite = model == ControllerModel.JoyConLeft ? ControllerModel.JoyConRight : ControllerModel.JoyConLeft;
        return _players.FirstOrDefault(p => p.Members.Count == 1 && p.Members[0].Model == opposite);
    }

    private int NextFreeIndex()
    {
        var used = _players.Select(p => p.Index).ToHashSet();
        return Enumerable.Range(0, MaxPlayers).FirstOrDefault(i => !used.Contains(i), _players.Count);
    }

    private void OnLost(ControllerLink link, string reason)
    {
        lock (_gate)
        {
            if (!_byAddress.TryGetValue(link.Address, out var e) || e.Member.Link != link) return;
            e.Member.Link = null;
            e.Member.LostAt = Environment.TickCount64;
            e.Member.Input = default;
            if (e.Member.MouseMode) _mouse.ReleaseAll();
            PushState(e.Player);
            Log?.Invoke($"{e.Member.Model.DisplayName()} perdue ({reason})");
        }
        link.Dispose();
    }

    private void Housekeeping()
    {
        lock (_gate)
        {
            long now = Environment.TickCount64;
            foreach (var p in _players.ToList())
            {
                foreach (var m in p.Members.Where(m => m.Link is null && m.LostAt is { } t && now - t > ReturnWindowMs).ToList())
                {
                    p.Members.Remove(m);
                    _byAddress.Remove(m.Address);
                }
                if (p.Members.Count == 0) RemovePlayer(p);
            }
        }
        _scanner.EnsureRunning();
    }

    private void RemovePlayer(Player p)
    {
        p.Pad?.Dispose();
        p.Pad = null;
        if (p.Index < Dsu.SlotCount) _dsu.Clear((byte)p.Index);
        _players.Remove(p);
    }

    // MARK: Input path (hot)

    private void OnReport(ControllerLink link, InputReport report)
    {
        lock (_gate)
        {
            if (!_byAddress.TryGetValue(link.Address, out var e) || e.Member.Link != link) return;
            var (player, member) = e;
            member.BatteryMillivolts = report.BatteryMillivolts;
            member.Charging = BatteryGauge.IsCharging(report.ChargeState, report.BatteryCurrent);

            var input = new CalibratedInput(report.Buttons, StickValue.Zero, StickValue.Zero);
            if (member.Model.IsJoyCon())
            {
                var raw = report.MainStickRaw(member.Model);
                var n = member.Stick1.Process(raw.X, raw.Y);
                input.LeftStick = new StickValue(n.X, n.Y);
            }
            else
            {
                var l = member.Stick1.Process(report.LeftStickRaw.X, report.LeftStickRaw.Y);
                var r = member.Stick2.Process(report.RightStickRaw.X, report.RightStickRaw.Y);
                input.LeftStick = new StickValue(l.X, l.Y);
                input.RightStick = new StickValue(r.X, r.Y);
                if (member.Model == ControllerModel.GameCube)
                {
                    input.LeftTrigger = GameCubeTrigger(report.LeftTriggerRaw);
                    input.RightTrigger = GameCubeTrigger(report.RightTriggerRaw);
                }
            }

            if (member.MouseMode)
            {
                DriveMouse(member, report, input);
                member.Input = default;
            }
            else member.Input = input;
            PushState(player);

            if (member == player.MotionSource && _settings.DsuServer && player.Index < Dsu.SlotCount)
            {
                var g = member.GyroBias.Process(report.Gyro);
                var motion = MotionConverter.Convert(report.Accel, g, (ulong)(System.Diagnostics.Stopwatch.GetTimestamp()
                    * 1_000_000.0 / System.Diagnostics.Stopwatch.Frequency));
                var mac = Switch2Command.HostAddressLE(link.Address).Reverse().ToArray();
                var info = new Dsu.SlotInfo((byte)player.Index, true, true, mac,
                    Dsu.SlotInfo.BatteryByte(BatteryGauge.Percent(member.BatteryMillivolts), member.Charging));
                _dsu.Update((byte)player.Index, info, player.State, motion);
            }
        }
    }

    private void PushState(Player p)
    {
        var s = p.Layout switch
        {
            PadLayout.Full => ControllerMapper.Full(p.Members.FirstOrDefault()?.Input ?? default,
                p.Members.FirstOrDefault()?.Model == ControllerModel.GameCube),
            PadLayout.Dual => ControllerMapper.Dual(p.Find(ControllerModel.JoyConLeft)?.Input, p.Find(ControllerModel.JoyConRight)?.Input),
            PadLayout.SingleLeft => ControllerMapper.SingleLeft(p.Members[0].Input),
            _ => ControllerMapper.SingleRight(p.Members[0].Input),
        };
        var shaper = new StickShaper(_settings.DeadZone);
        var l = shaper.Shape(s.LeftStick.X, s.LeftStick.Y);
        var r = shaper.Shape(s.RightStick.X, s.RightStick.Y);
        s.LeftStick = new StickValue(l.X, l.Y);
        s.RightStick = new StickValue(r.X, r.Y);
        if (_settings.NintendoLayout) s.Buttons = ControllerMapper.SwapToLabels(s.Buttons);
        p.State = s;
        p.Pad?.Send(s);
    }

    /// <summary>GameCube triggers rest near 32 and reach their first stop around 190.</summary>
    private static double GameCubeTrigger(byte raw) => Math.Clamp((raw - 37) / (190.0 - 37), 0, 1);

    private void DriveMouse(Member m, InputReport report, CalibratedInput input)
    {
        _mouse.Sensitivity = _settings.MouseSensitivity;
        if (m.Mouse.Delta(report.MouseX, report.MouseY, report.MouseDistance) is { } d) _mouse.Move(d.Dx, d.Dy);
        bool right = m.Model == ControllerModel.JoyConRight;
        _mouse.SetButtons((report.Buttons & (right ? Switch2Buttons.R : Switch2Buttons.L)) != 0,
                          (report.Buttons & (right ? Switch2Buttons.ZR : Switch2Buttons.ZL)) != 0);
        var scroll = new StickShaper(0.2).Shape(input.LeftStick.X, input.LeftStick.Y);
        _mouse.Scroll(scroll.X, scroll.Y);
    }

    // MARK: Outputs

    private void EnsurePad(Player p)
    {
        if (!_settings.VirtualGamepad || p.Pad is not null) return;
        p.Pad = VirtualPad.TryCreate(
            (strong, weak) =>
            {
                double k;
                List<ControllerLink> links;
                lock (_gate)
                {
                    k = _settings.RumbleStrength;
                    links = p.Members.Select(m => m.Link).OfType<ControllerLink>().ToList();
                }
                foreach (var l in links) l.SetRumble(strong * k, weak * k);
            },
            // Light the Joy-Con LEDs like the XInput slot the game sees.
            index => { lock (_gate) RefreshLeds(p); });
    }

    private static byte LedFor(Player p) => Switch2Command.LedMask(p.Pad?.UserIndex ?? p.Index);

    private void RefreshLeds(Player p)
    {
        foreach (var m in p.Members) m.Link?.SetPlayerLed(LedFor(p));
    }

    /// <summary>Retries ViGEmBus after the user installed it.</summary>
    public void RetryVirtualPads()
    {
        lock (_gate) foreach (var p in _players) EnsurePad(p);
    }

    // MARK: Actions from the UI

    public void Identify(int index)
    {
        lock (_gate) _players.FirstOrDefault(p => p.Index == index)?.Members.ForEach(m => m.Link?.Identify());
    }

    public void Disconnect(ulong address)
    {
        ControllerLink? link = null;
        lock (_gate)
        {
            if (!_byAddress.TryGetValue(address, out var e)) return;
            link = e.Member.Link;
            e.Player.Members.Remove(e.Member);
            _byAddress.Remove(address);
            if (e.Player.Members.Count == 0) RemovePlayer(e.Player); else PushState(e.Player);
        }
        link?.Dispose();   // releasing every WinRT reference lets Windows drop the link
    }

    public void Split(int index)
    {
        lock (_gate)
        {
            var p = _players.FirstOrDefault(x => x.Index == index);
            if (p is null || p.Layout != PadLayout.Dual || p.Find(ControllerModel.JoyConLeft) is not { } left) return;
            p.Members.Remove(left);
            var q = new Player(NextFreeIndex());
            q.Members.Add(left);
            _players.Add(q);
            _players.Sort((a, b) => a.Index.CompareTo(b.Index));
            _byAddress[left.Address] = (q, left);
            EnsurePad(q);
            RefreshLeds(p); RefreshLeds(q);
            PushState(p); PushState(q);
        }
    }

    public void Merge(int a, int b)
    {
        lock (_gate)
        {
            var pa = _players.FirstOrDefault(x => x.Index == a);
            var pb = _players.FirstOrDefault(x => x.Index == b);
            if (pa is null || pb is null || pa.Members.Count != 1 || pb.Members.Count != 1) return;
            var ma = pa.Members[0];
            var mb = pb.Members[0];
            if (!ma.Model.IsJoyCon() || !mb.Model.IsJoyCon() || ma.Model == mb.Model) return;
            pa.Members.Add(mb);
            _byAddress[mb.Address] = (pa, mb);
            RemovePlayer(pb);
            RefreshLeds(pa);
            PushState(pa);
        }
    }

    public void ToggleMouse(ulong address)
    {
        lock (_gate)
        {
            if (!_byAddress.TryGetValue(address, out var e) || !e.Member.Model.IsJoyCon()) return;
            e.Member.MouseMode = !e.Member.MouseMode;
            e.Member.Mouse.Reset();
            if (!e.Member.MouseMode) _mouse.ReleaseAll();
        }
    }

    public IReadOnlyList<PlayerSnapshot> Snapshot()
    {
        lock (_gate)
        {
            return _players.Select(p => new PlayerSnapshot(p.Index, p.Layout, p.Members.Select(m => new MemberSnapshot(
                m.Address, m.Model, m.Info?.HighlightColor, BatteryGauge.Percent(m.BatteryMillivolts), m.Charging,
                m.Link?.ReportRate ?? 0, m.Link is not null, m.MouseMode, m.Stick1.IsFactory, m.Link?.LowLatency ?? false)).ToList(),
                p.State, p.Pad is not null)).ToList();
        }
    }

    public void Dispose()
    {
        _housekeeping.Dispose();
        lock (_gate)
        {
            foreach (var p in _players)
            {
                p.Pad?.Dispose();
                foreach (var m in p.Members) m.Link?.Dispose();
            }
            _players.Clear();
        }
    }
}
