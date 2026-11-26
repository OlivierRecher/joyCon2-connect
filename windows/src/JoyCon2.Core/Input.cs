namespace JoyCon2.Core;

/// <summary>Raw Switch 2 button bits (u32 LE at offset 0x04 of input report 0x05).</summary>
[Flags]
public enum Switch2Buttons : uint
{
    None = 0,
    Y = 0x0000_0001, X = 0x0000_0002, B = 0x0000_0004, A = 0x0000_0008,
    SrRight = 0x0000_0010, SlRight = 0x0000_0020, R = 0x0000_0040, ZR = 0x0000_0080,
    Minus = 0x0000_0100, Plus = 0x0000_0200, RightStick = 0x0000_0400, LeftStick = 0x0000_0800,
    Home = 0x0000_1000, Capture = 0x0000_2000, C = 0x0000_4000,
    Down = 0x0001_0000, Up = 0x0002_0000, Right = 0x0004_0000, Left = 0x0008_0000,
    SrLeft = 0x0010_0000, SlLeft = 0x0020_0000, L = 0x0040_0000, ZL = 0x0080_0000,
    GR = 0x0100_0000, GL = 0x0200_0000,
}

/// <summary>Input report 0x05, common to every Switch 2 controller.</summary>
public sealed class InputReport
{
    public const int MinimumLength = 0x3C;

    public uint Counter { get; private init; }
    public Switch2Buttons Buttons { get; private init; }
    public (int X, int Y) LeftStickRaw { get; private init; }
    public (int X, int Y) RightStickRaw { get; private init; }
    public ushort MouseX { get; private init; }
    public ushort MouseY { get; private init; }
    public ushort MouseQuality { get; private init; }
    public ushort MouseDistance { get; private init; }
    public (short X, short Y, short Z) Magnetometer { get; private init; }
    public ushort BatteryMillivolts { get; private init; }
    public byte ChargeState { get; private init; }
    public short BatteryCurrent { get; private init; }
    public uint MotionTimestamp { get; private init; }
    public short TemperatureRaw { get; private init; }
    public (short X, short Y, short Z) Accel { get; private init; }
    public (short X, short Y, short Z) Gyro { get; private init; }
    public byte LeftTriggerRaw { get; private init; }
    public byte RightTriggerRaw { get; private init; }

    public static InputReport? Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < MinimumLength) return null;
        return new InputReport
        {
            Counter = LE.U32(d, 0x00),
            Buttons = (Switch2Buttons)LE.U32(d, 0x04),
            LeftStickRaw = LE.Packed12(d, 0x0A),
            RightStickRaw = LE.Packed12(d, 0x0D),
            MouseX = LE.U16(d, 0x10), MouseY = LE.U16(d, 0x12),
            MouseQuality = LE.U16(d, 0x14), MouseDistance = LE.U16(d, 0x16),
            Magnetometer = (LE.I16(d, 0x19), LE.I16(d, 0x1B), LE.I16(d, 0x1D)),
            BatteryMillivolts = LE.U16(d, 0x1F),
            ChargeState = LE.U8(d, 0x21),
            BatteryCurrent = LE.I16(d, 0x22),
            MotionTimestamp = LE.U32(d, 0x2A),
            TemperatureRaw = LE.I16(d, 0x2E),
            Accel = (LE.I16(d, 0x30), LE.I16(d, 0x32), LE.I16(d, 0x34)),
            Gyro = (LE.I16(d, 0x36), LE.I16(d, 0x38), LE.I16(d, 0x3A)),
            LeftTriggerRaw = LE.U8(d, 0x3C),
            RightTriggerRaw = LE.U8(d, 0x3D),
        };
    }

    /// <summary>A Joy-Con's single stick: left unit in the first field, right unit in the second.</summary>
    public (int X, int Y) MainStickRaw(ControllerModel model) =>
        model == ControllerModel.JoyConRight ? RightStickRaw : LeftStickRaw;
}

/// <summary>Battery percentage from voltage (joycon2android discharge table, Joy-Con 2, 2026-11-19).</summary>
public static class BatteryGauge
{
    private static readonly (int Mv, int Percent)[] Table =
    [
        (3685, 100), (3592, 90), (3503, 80), (3423, 70), (3345, 60), (3279, 50), (3242, 40),
        (3212, 30), (3178, 20), (3135, 12), (3127, 8), (3090, 5), (2997, 3), (2804, 1), (2390, 0),
    ];

    public static int Percent(int mv)
    {
        if (mv <= 0) return 0;
        if (mv >= Table[0].Mv) return 100;
        for (int i = 1; i < Table.Length; i++)
        {
            if (mv < Table[i].Mv) continue;
            var hi = Table[i - 1];
            var lo = Table[i];
            double t = (double)(mv - lo.Mv) / (hi.Mv - lo.Mv);
            return (int)Math.Round(lo.Percent + t * (hi.Percent - lo.Percent), MidpointRounding.AwayFromZero);
        }
        return 0;
    }

    public static bool IsCharging(byte chargeState, short current) => current > 0 || chargeState > 0x20;
}

/// <summary>Stick calibration: centre and span above / below it, per axis.</summary>
public sealed record StickCalibration(int CenterX, int CenterY, int AboveX, int AboveY, int BelowX, int BelowY)
{
    public const int DefaultSpan = 1150;
    public static readonly StickCalibration Default = new(2048, 2048, DefaultSpan, DefaultSpan, DefaultSpan, DefaultSpan);

    public static StickCalibration? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 9) return null;
        if (b[0] == 0xFF && b[1] == 0xFF && b[2] == 0xFF) return null;
        var c = LE.Packed12(b, 0);
        var a = LE.Packed12(b, 3);
        var l = LE.Packed12(b, 6);
        var cal = new StickCalibration(c.X, c.Y, a.X, a.Y, l.X, l.Y);
        return cal.IsPlausible ? cal : null;
    }

    /// <summary>User calibration blocks start with the magic B2 A1.</summary>
    public static StickCalibration? ParseUserBlock(ReadOnlySpan<byte> b) =>
        b.Length >= 11 && b[0] == 0xB2 && b[1] == 0xA1 ? Parse(b[2..]) : null;

    public bool IsPlausible =>
        new[] { CenterX, CenterY }.All(v => v is >= 1000 and <= 3100) &&
        new[] { AboveX, AboveY, BelowX, BelowY }.All(v => v is >= 400 and <= 2047);

    public (double X, double Y) Normalize(int x, int y) => (Axis(x, CenterX, AboveX, BelowX), Axis(y, CenterY, AboveY, BelowY));

    private static double Axis(int raw, int center, int above, int below)
    {
        double d = raw - center;
        double v = d > 0 ? (above > 0 ? d / above : 0) : (below > 0 ? d / below : 0);
        return Math.Clamp(v, -1, 1);
    }
}

/// <summary>Learns the centre without a factory calibration and widens spans to the furthest reading.</summary>
public sealed class AdaptiveStickCalibrator
{
    public const int WindowSize = 30;
    private const int StillTolerance = 24;
    private readonly Queue<(int X, int Y)> _window = new();
    private bool _learningCenter;

    public StickCalibration Calibration { get; private set; }
    public bool IsFactory { get; private set; }

    public AdaptiveStickCalibrator(StickCalibration? factory)
    {
        Calibration = factory ?? StickCalibration.Default;
        IsFactory = factory is not null;
        _learningCenter = factory is null;
    }

    public (double X, double Y) Process(int x, int y)
    {
        if (_learningCenter) LearnCenter(x, y);
        Widen(x, y);
        return Calibration.Normalize(x, y);
    }

    private void LearnCenter(int x, int y)
    {
        _window.Enqueue((x, y));
        if (_window.Count > WindowSize) _window.Dequeue();
        if (_window.Count < WindowSize) return;
        int minX = _window.Min(p => p.X), maxX = _window.Max(p => p.X);
        int minY = _window.Min(p => p.Y), maxY = _window.Max(p => p.Y);
        if (maxX - minX > StillTolerance || maxY - minY > StillTolerance) return;
        Calibration = Calibration with { CenterX = _window.Sum(p => p.X) / WindowSize, CenterY = _window.Sum(p => p.Y) / WindowSize };
        _learningCenter = false;
        _window.Clear();
    }

    private void Widen(int x, int y)
    {
        if (_learningCenter) return;
        int dx = x - Calibration.CenterX, dy = y - Calibration.CenterY;
        if (Math.Abs(dx) >= 2000 || Math.Abs(dy) >= 2000) return;
        var c = Calibration;
        if (dx > c.AboveX) c = c with { AboveX = dx };
        if (-dx > c.BelowX) c = c with { BelowX = -dx };
        if (dy > c.AboveY) c = c with { AboveY = dy };
        if (-dy > c.BelowY) c = c with { BelowY = -dy };
        Calibration = c;
    }
}

/// <summary>Radial dead zone plus an outer rim counted as full tilt.</summary>
public readonly record struct StickShaper(double DeadZone = 0.08, double Rim = 0.10)
{
    public (double X, double Y) Shape(double x, double y)
    {
        double m = Math.Sqrt(x * x + y * y);
        if (m <= DeadZone || m == 0) return (0, 0);
        double usable = Math.Max(0.01, 1 - DeadZone - Rim);
        double scaled = Math.Min(1, (m - DeadZone) / usable);
        return (x / m * scaled, y / m * scaled);
    }
}
