namespace JoyCon2.Core;

/// <summary>Output-side buttons, named by position (south = bottom face button).</summary>
[Flags]
public enum PadButtons : uint
{
    None = 0,
    South = 1 << 0, East = 1 << 1, West = 1 << 2, North = 1 << 3,
    LB = 1 << 4, RB = 1 << 5, Back = 1 << 6, Start = 1 << 7,
    Guide = 1 << 8, LS = 1 << 9, RS = 1 << 10,
    Up = 1 << 11, Down = 1 << 12, Left = 1 << 13, Right = 1 << 14,
    Share = 1 << 15, C = 1 << 16, GL = 1 << 17, GR = 1 << 18,
}

public readonly record struct StickValue(double X, double Y)
{
    public static readonly StickValue Zero = new(0, 0);
}

public record struct GamepadState(PadButtons Buttons, StickValue LeftStick, StickValue RightStick, double LeftTrigger, double RightTrigger);

/// <summary>IMU sample in the cemuhook/DSU frame (g and °/s).</summary>
public record struct MotionSample(float AccelX, float AccelY, float AccelZ, float GyroPitch, float GyroYaw, float GyroRoll, ulong TimestampMicros);

public enum PadLayout { Full, Dual, SingleLeft, SingleRight }

/// <summary>One controller after stick calibration. For a Joy-Con, LeftStick is its only stick.</summary>
public record struct CalibratedInput(Switch2Buttons Buttons, StickValue LeftStick, StickValue RightStick, double LeftTrigger = 0, double RightTrigger = 0);

/// <summary>Switch layout → positional pad (docs/PROTOCOL.md).</summary>
public static class ControllerMapper
{
    private static bool Has(Switch2Buttons b, Switch2Buttons f) => (b & f) != 0;

    public static GamepadState Full(CalibratedInput i, bool analogTriggers = false)
    {
        var b = i.Buttons;
        var o = PadButtons.None;
        if (Has(b, Switch2Buttons.B)) o |= PadButtons.South;
        if (Has(b, Switch2Buttons.A)) o |= PadButtons.East;
        if (Has(b, Switch2Buttons.Y)) o |= PadButtons.West;
        if (Has(b, Switch2Buttons.X)) o |= PadButtons.North;
        if (Has(b, Switch2Buttons.L)) o |= PadButtons.LB;
        if (Has(b, Switch2Buttons.R)) o |= PadButtons.RB;
        o |= CommonLeft(b) | CommonRight(b);
        double lt = Has(b, Switch2Buttons.ZL) ? 1 : 0, rt = Has(b, Switch2Buttons.ZR) ? 1 : 0;
        if (analogTriggers) { lt = Math.Max(lt, i.LeftTrigger); rt = Math.Max(rt, i.RightTrigger); }
        return new GamepadState(o, i.LeftStick, i.RightStick, lt, rt);
    }

    public static GamepadState Dual(CalibratedInput? left, CalibratedInput? right)
    {
        var s = new GamepadState();
        var o = PadButtons.None;
        if (left is { } l)
        {
            if (Has(l.Buttons, Switch2Buttons.L)) o |= PadButtons.LB;
            o |= CommonLeft(l.Buttons);
            s.LeftStick = l.LeftStick;
            s.LeftTrigger = Has(l.Buttons, Switch2Buttons.ZL) ? 1 : 0;
        }
        if (right is { } r)
        {
            var b = r.Buttons;
            if (Has(b, Switch2Buttons.B)) o |= PadButtons.South;
            if (Has(b, Switch2Buttons.A)) o |= PadButtons.East;
            if (Has(b, Switch2Buttons.Y)) o |= PadButtons.West;
            if (Has(b, Switch2Buttons.X)) o |= PadButtons.North;
            if (Has(b, Switch2Buttons.R)) o |= PadButtons.RB;
            o |= CommonRight(b);
            s.RightStick = r.LeftStick;
            s.RightTrigger = Has(b, Switch2Buttons.ZR) ? 1 : 0;
        }
        s.Buttons = o;
        return s;
    }

    /// <summary>Left Joy-Con turned a quarter counter-clockwise (rail up, stick on the left).</summary>
    public static GamepadState SingleLeft(CalibratedInput i)
    {
        var b = i.Buttons;
        var o = PadButtons.None;
        if (Has(b, Switch2Buttons.Up)) o |= PadButtons.West;
        if (Has(b, Switch2Buttons.Right)) o |= PadButtons.North;
        if (Has(b, Switch2Buttons.Down)) o |= PadButtons.East;
        if (Has(b, Switch2Buttons.Left)) o |= PadButtons.South;
        if (Has(b, Switch2Buttons.SlLeft)) o |= PadButtons.LB;
        if (Has(b, Switch2Buttons.SrLeft)) o |= PadButtons.RB;
        if (Has(b, Switch2Buttons.Minus)) o |= PadButtons.Start;
        if (Has(b, Switch2Buttons.Capture)) o |= PadButtons.Back;
        if (Has(b, Switch2Buttons.LeftStick)) o |= PadButtons.LS;
        return new GamepadState(o, new StickValue(-i.LeftStick.Y, i.LeftStick.X), StickValue.Zero,
            Has(b, Switch2Buttons.ZL) ? 1 : 0, Has(b, Switch2Buttons.L) ? 1 : 0);
    }

    /// <summary>Right Joy-Con turned a quarter clockwise (rail up, stick on the left).</summary>
    public static GamepadState SingleRight(CalibratedInput i)
    {
        var b = i.Buttons;
        var o = PadButtons.None;
        if (Has(b, Switch2Buttons.X)) o |= PadButtons.East;
        if (Has(b, Switch2Buttons.A)) o |= PadButtons.South;
        if (Has(b, Switch2Buttons.B)) o |= PadButtons.West;
        if (Has(b, Switch2Buttons.Y)) o |= PadButtons.North;
        if (Has(b, Switch2Buttons.SlRight)) o |= PadButtons.LB;
        if (Has(b, Switch2Buttons.SrRight)) o |= PadButtons.RB;
        if (Has(b, Switch2Buttons.Plus)) o |= PadButtons.Start;
        if (Has(b, Switch2Buttons.Home)) o |= PadButtons.Guide;
        if (Has(b, Switch2Buttons.C)) o |= PadButtons.Back;
        if (Has(b, Switch2Buttons.RightStick)) o |= PadButtons.LS;
        return new GamepadState(o, new StickValue(i.LeftStick.Y, -i.LeftStick.X), StickValue.Zero,
            Has(b, Switch2Buttons.R) ? 1 : 0, Has(b, Switch2Buttons.ZR) ? 1 : 0);
    }

    /// <summary>Label-based layout (A sends A) instead of positional.</summary>
    public static PadButtons SwapToLabels(PadButtons b)
    {
        var o = b & ~(PadButtons.South | PadButtons.East | PadButtons.West | PadButtons.North);
        if (b.HasFlag(PadButtons.South)) o |= PadButtons.East;
        if (b.HasFlag(PadButtons.East)) o |= PadButtons.South;
        if (b.HasFlag(PadButtons.West)) o |= PadButtons.North;
        if (b.HasFlag(PadButtons.North)) o |= PadButtons.West;
        return o;
    }

    private static PadButtons CommonLeft(Switch2Buttons b)
    {
        var o = PadButtons.None;
        if (Has(b, Switch2Buttons.Minus)) o |= PadButtons.Back;
        if (Has(b, Switch2Buttons.Capture)) o |= PadButtons.Share;
        if (Has(b, Switch2Buttons.LeftStick)) o |= PadButtons.LS;
        if (Has(b, Switch2Buttons.Up)) o |= PadButtons.Up;
        if (Has(b, Switch2Buttons.Down)) o |= PadButtons.Down;
        if (Has(b, Switch2Buttons.Left)) o |= PadButtons.Left;
        if (Has(b, Switch2Buttons.Right)) o |= PadButtons.Right;
        if (Has(b, Switch2Buttons.GL)) o |= PadButtons.GL;
        return o;
    }

    private static PadButtons CommonRight(Switch2Buttons b)
    {
        var o = PadButtons.None;
        if (Has(b, Switch2Buttons.Plus)) o |= PadButtons.Start;
        if (Has(b, Switch2Buttons.Home)) o |= PadButtons.Guide;
        if (Has(b, Switch2Buttons.RightStick)) o |= PadButtons.RS;
        if (Has(b, Switch2Buttons.C)) o |= PadButtons.C;
        if (Has(b, Switch2Buttons.GR)) o |= PadButtons.GR;
        return o;
    }
}

/// <summary>XInput (Xbox 360) report fields as ViGEm expects them.</summary>
public readonly record struct XInputReport(ushort Buttons, byte LeftTrigger, byte RightTrigger,
    short ThumbLX, short ThumbLY, short ThumbRX, short ThumbRY)
{
    public const ushort DpadUp = 0x0001, DpadDown = 0x0002, DpadLeft = 0x0004, DpadRight = 0x0008;
    public const ushort Start = 0x0010, Back = 0x0020, LeftThumb = 0x0040, RightThumb = 0x0080;
    public const ushort LeftShoulder = 0x0100, RightShoulder = 0x0200, Guide = 0x0400;
    public const ushort A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;

    public static XInputReport From(GamepadState s)
    {
        var b = s.Buttons;
        ushort o = 0;
        void Map(PadButtons p, ushort x) { if (b.HasFlag(p)) o |= x; }
        Map(PadButtons.Up, DpadUp); Map(PadButtons.Down, DpadDown);
        Map(PadButtons.Left, DpadLeft); Map(PadButtons.Right, DpadRight);
        Map(PadButtons.Start, Start); Map(PadButtons.Back, Back);
        Map(PadButtons.LS, LeftThumb); Map(PadButtons.RS, RightThumb);
        Map(PadButtons.LB, LeftShoulder); Map(PadButtons.RB, RightShoulder);
        Map(PadButtons.Guide, Guide);
        Map(PadButtons.South, A); Map(PadButtons.East, B); Map(PadButtons.West, X); Map(PadButtons.North, Y);
        return new XInputReport(o, Trigger(s.LeftTrigger), Trigger(s.RightTrigger),
            Axis(s.LeftStick.X), Axis(s.LeftStick.Y), Axis(s.RightStick.X), Axis(s.RightStick.Y));
    }

    public static short Axis(double v) => (short)Math.Round(Math.Clamp(v, -1, 1) * 32767, MidpointRounding.AwayFromZero);
    public static byte Trigger(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
}
