using JoyCon2.Core;
using JoyCon2Connect.Linux.Native;

namespace JoyCon2Connect.Linux.Output;

/// <summary>evdev values of a gamepad state, exactly as the Linux xpad driver reports an Xbox 360 pad.</summary>
public readonly record struct EvdevPadState(int LX, int LY, int RX, int RY, int LT, int RT, int HatX, int HatY,
    bool A, bool B, bool X, bool Y, bool LB, bool RB, bool Back, bool Start, bool Guide, bool LS, bool RS)
{
    public static EvdevPadState From(GamepadState s)
    {
        var x = XInputReport.From(s);
        var b = s.Buttons;
        // evdev Y grows downwards (xpad inverts it), XInput Y grows upwards.
        static int InvertY(short v) => -v;
        return new EvdevPadState(
            x.ThumbLX, InvertY(x.ThumbLY), x.ThumbRX, InvertY(x.ThumbRY), x.LeftTrigger, x.RightTrigger,
            (b.HasFlag(PadButtons.Right) ? 1 : 0) - (b.HasFlag(PadButtons.Left) ? 1 : 0),
            (b.HasFlag(PadButtons.Down) ? 1 : 0) - (b.HasFlag(PadButtons.Up) ? 1 : 0),
            b.HasFlag(PadButtons.South), b.HasFlag(PadButtons.East), b.HasFlag(PadButtons.West), b.HasFlag(PadButtons.North),
            b.HasFlag(PadButtons.LB), b.HasFlag(PadButtons.RB), b.HasFlag(PadButtons.Back), b.HasFlag(PadButtons.Start),
            b.HasFlag(PadButtons.Guide), b.HasFlag(PadButtons.LS), b.HasFlag(PadButtons.RS));
    }
}

/// <summary>Virtual Xbox 360 controller through uinput, with the xpad identity (045E:028E, USB,
/// version 0x0114): SDL, Steam, Proton/Wine and native games all know it. Rumble requests from
/// games arrive as force-feedback uploads on the same fd.</summary>
public sealed class VirtualPad : IDisposable
{
    public const ushort Vendor = 0x045E, Product = 0x028E, Version = 0x0114;
    public const string DeviceName = "Microsoft X-Box 360 pad";

    public static string? Error { get; private set; }

    private readonly UInputDevice _device;
    private readonly Action<double, double> _onRumble;
    private readonly Thread _feedbackThread;
    private readonly Dictionary<short, (ushort Strong, ushort Weak, ushort Length)> _effects = [];
    private readonly Dictionary<short, long> _playingUntil = [];
    private EvdevPadState? _last;
    private volatile bool _stopping;

    public static VirtualPad? TryCreate(int playerIndex, Action<double, double> onRumble)
    {
        try
        {
            var pad = new VirtualPad(playerIndex, onRumble);
            Error = null;
            return pad;
        }
        catch (UInputException e)
        {
            Error = e.Message;
            return null;
        }
    }

    private VirtualPad(int playerIndex, Action<double, double> onRumble)
    {
        _onRumble = onRumble;
        ushort[] keys = [Ev.BtnA, Ev.BtnB, Ev.BtnX, Ev.BtnY, Ev.BtnTL, Ev.BtnTR, Ev.BtnSelect, Ev.BtnStart, Ev.BtnMode, Ev.BtnThumbL, Ev.BtnThumbR];
        UInputDevice.AbsAxis[] axes =
        [
            new(Ev.AbsX, -32768, 32767, 16, 128), new(Ev.AbsY, -32768, 32767, 16, 128),
            new(Ev.AbsRX, -32768, 32767, 16, 128), new(Ev.AbsRY, -32768, 32767, 16, 128),
            new(Ev.AbsZ, 0, 255), new(Ev.AbsRZ, 0, 255),
            new(Ev.AbsHat0X, -1, 1), new(Ev.AbsHat0Y, -1, 1),
        ];
        _device = UInputDevice.Create(DeviceName, new InputId { BusType = Ev.BusUsb, Vendor = Vendor, Product = Product, Version = Version },
            keys, axes, [], rumble: true, phys: $"joycon2-connect/player{playerIndex + 1}");
        _feedbackThread = new Thread(FeedbackLoop) { IsBackground = true, Name = $"uinput-ff-{playerIndex + 1}" };
        _feedbackThread.Start();
    }

    /// <summary>Sends only what changed since the last state (the kernel would drop repeats anyway).</summary>
    public void Send(GamepadState state)
    {
        var s = EvdevPadState.From(state);
        var o = _last;
        void Abs(ushort code, int v, int? old) { if (old != v) _device.Add(Ev.Abs, code, v); }
        void Key(ushort code, bool v, bool? old) { if (old != v) _device.Add(Ev.Key, code, v ? 1 : 0); }
        Abs(Ev.AbsX, s.LX, o?.LX); Abs(Ev.AbsY, s.LY, o?.LY);
        Abs(Ev.AbsRX, s.RX, o?.RX); Abs(Ev.AbsRY, s.RY, o?.RY);
        Abs(Ev.AbsZ, s.LT, o?.LT); Abs(Ev.AbsRZ, s.RT, o?.RT);
        Abs(Ev.AbsHat0X, s.HatX, o?.HatX); Abs(Ev.AbsHat0Y, s.HatY, o?.HatY);
        Key(Ev.BtnA, s.A, o?.A); Key(Ev.BtnB, s.B, o?.B); Key(Ev.BtnX, s.X, o?.X); Key(Ev.BtnY, s.Y, o?.Y);
        Key(Ev.BtnTL, s.LB, o?.LB); Key(Ev.BtnTR, s.RB, o?.RB);
        Key(Ev.BtnSelect, s.Back, o?.Back); Key(Ev.BtnStart, s.Start, o?.Start); Key(Ev.BtnMode, s.Guide, o?.Guide);
        Key(Ev.BtnThumbL, s.LS, o?.LS); Key(Ev.BtnThumbR, s.RS, o?.RS);
        _last = s;
        _device.Flush();
    }

    // MARK: Force feedback

    private void FeedbackLoop()
    {
        (double Strong, double Weak) lastSent = (0, 0);
        long lastSentAt = 0;
        try
        {
            while (!_stopping)
            {
                if (_device.TryReadEvent(out var ev, 100)) Handle(ev);
                var now = Environment.TickCount64;
                var current = CurrentRumble(now);
                // Re-send while active: the controller link drops a request it has not seen for 3 s.
                if (current != lastSent || (current != (0, 0) && now - lastSentAt >= 1000))
                {
                    lastSent = current;
                    lastSentAt = now;
                    try { _onRumble(current.Strong, current.Weak); } catch { /* never kill the feedback thread */ }
                }
            }
        }
        finally { _device.Dispose(); }
    }

    private void Handle(InputEvent ev)
    {
        if (ev.Type == Ev.UInput && ev.Code == Ev.UiFfUpload)
        {
            if (_device.AcceptUpload((uint)ev.Value) is { } effect)
                lock (_effects) _effects[effect.Id] = (effect.StrongMagnitude, effect.WeakMagnitude, effect.ReplayLength);
        }
        else if (ev.Type == Ev.UInput && ev.Code == Ev.UiFfErase)
        {
            if (_device.AcceptErase((uint)ev.Value) is { } id)
                lock (_effects) { _effects.Remove((short)id); _playingUntil.Remove((short)id); }
        }
        else if (ev.Type == Ev.Ff && ev.Code < 0x50)
        {
            // EV_FF with an effect id as code: value > 0 = play (repeat count), 0 = stop.
            short id = (short)ev.Code;
            lock (_effects)
            {
                if (ev.Value > 0 && _effects.TryGetValue(id, out var e))
                    _playingUntil[id] = e.Length == 0 ? long.MaxValue : Environment.TickCount64 + (long)e.Length * ev.Value;
                else _playingUntil.Remove(id);
            }
        }
    }

    private (double Strong, double Weak) CurrentRumble(long now)
    {
        lock (_effects)
        {
            double strong = 0, weak = 0;
            foreach (var (id, until) in _playingUntil.ToList())
            {
                if (now >= until || !_effects.TryGetValue(id, out var e)) { _playingUntil.Remove(id); continue; }
                strong = Math.Max(strong, e.Strong / 65535.0);
                weak = Math.Max(weak, e.Weak / 65535.0);
            }
            return (strong, weak);
        }
    }

    /// <summary>The feedback thread destroys the device within 100 ms. No join: Dispose runs under the
    /// hub lock, which the rumble callback may be waiting for.</summary>
    public void Dispose() => _stopping = true;
}
