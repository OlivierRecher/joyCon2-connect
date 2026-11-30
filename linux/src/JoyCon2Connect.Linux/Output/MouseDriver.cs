using JoyCon2Connect.Linux.Native;

namespace JoyCon2Connect.Linux.Output;

/// <summary>Pointer control from the Joy-Con 2 optical sensor through a uinput mouse: works the
/// same under X11 and Wayland. The device is created on first use only.</summary>
public sealed class MouseDriver : IDisposable
{
    public double Sensitivity { get; set; } = 0.35;
    public static string? Error { get; private set; }

    private UInputDevice? _device;
    private bool _failed;
    private bool _left, _right;
    private double _remX, _remY;
    private double _wheelRemX, _wheelRemY;

    private UInputDevice? Device()
    {
        if (_device is not null || _failed) return _device;
        try
        {
            _device = UInputDevice.Create("JoyCon2 Connect Mouse",
                new InputId { BusType = Ev.BusVirtual, Vendor = 0x057E, Product = 0x0001, Version = 1 },
                [Ev.BtnLeft, Ev.BtnRight, Ev.BtnMiddle], [],
                [Ev.RelX, Ev.RelY, Ev.RelWheel, Ev.RelHWheel, Ev.RelWheelHiRes, Ev.RelHWheelHiRes], rumble: false,
                phys: "joycon2-connect/mouse");
            Error = null;
        }
        catch (UInputException e)
        {
            Error = e.Message;
            _failed = true;
        }
        return _device;
    }

    public void Move(int dx, int dy)
    {
        double fx = dx * Sensitivity + _remX, fy = dy * Sensitivity + _remY;
        int ix = (int)Math.Truncate(fx), iy = (int)Math.Truncate(fy);
        _remX = fx - ix; _remY = fy - iy;
        if ((ix == 0 && iy == 0) || Device() is not { } d) return;
        if (ix != 0) d.Add(Ev.Rel, Ev.RelX, ix);
        if (iy != 0) d.Add(Ev.Rel, Ev.RelY, iy);
        d.Flush();
    }

    public void SetButtons(bool left, bool right)
    {
        if (left == _left && right == _right) return;
        if (Device() is not { } d) return;
        if (left != _left) { _left = left; d.Add(Ev.Key, Ev.BtnLeft, left ? 1 : 0); }
        if (right != _right) { _right = right; d.Add(Ev.Key, Ev.BtnRight, right ? 1 : 0); }
        d.Flush();
    }

    /// <summary>Same scale as Windows (stick deflection × 40 per report, 120 = one notch),
    /// sent as high-resolution wheel events plus whole notches for older clients.</summary>
    public void Scroll(double x, double y)
    {
        int sy = (int)Math.Round(y * 40), sx = (int)Math.Round(x * 40);
        if ((sx == 0 && sy == 0) || Device() is not { } d) return;
        if (sy != 0)
        {
            d.Add(Ev.Rel, Ev.RelWheelHiRes, sy);
            _wheelRemY += sy;
            int notches = (int)(_wheelRemY / 120);
            if (notches != 0) { d.Add(Ev.Rel, Ev.RelWheel, notches); _wheelRemY -= notches * 120; }
        }
        if (sx != 0)
        {
            d.Add(Ev.Rel, Ev.RelHWheelHiRes, sx);
            _wheelRemX += sx;
            int notches = (int)(_wheelRemX / 120);
            if (notches != 0) { d.Add(Ev.Rel, Ev.RelHWheel, notches); _wheelRemX -= notches * 120; }
        }
        d.Flush();
    }

    public void ReleaseAll() => SetButtons(false, false);

    public void Dispose() => _device?.Dispose();
}
