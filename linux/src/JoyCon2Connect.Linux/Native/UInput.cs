using System.Runtime.InteropServices;
using System.Text;

namespace JoyCon2Connect.Linux.Native;

/// <summary>Linux input event codes (linux/input-event-codes.h) used by the virtual devices.</summary>
internal static class Ev
{
    public const ushort Syn = 0x00, Key = 0x01, Rel = 0x02, Abs = 0x03, Ff = 0x15, UInput = 0x0101;
    public const ushort SynReport = 0;

    // Gamepad keys. Xbox 360 pads (xpad) report the X button as BTN_X (0x133) and Y as BTN_Y (0x134),
    // which SDL's mapping database for 045E:028E expects.
    public const ushort BtnA = 0x130, BtnB = 0x131, BtnX = 0x133, BtnY = 0x134;
    public const ushort BtnTL = 0x136, BtnTR = 0x137, BtnSelect = 0x13A, BtnStart = 0x13B, BtnMode = 0x13C;
    public const ushort BtnThumbL = 0x13D, BtnThumbR = 0x13E;

    public const ushort AbsX = 0x00, AbsY = 0x01, AbsZ = 0x02, AbsRX = 0x03, AbsRY = 0x04, AbsRZ = 0x05;
    public const ushort AbsHat0X = 0x10, AbsHat0Y = 0x11;

    public const ushort BtnLeft = 0x110, BtnRight = 0x111, BtnMiddle = 0x112;
    public const ushort RelX = 0x00, RelY = 0x01, RelHWheel = 0x06, RelWheel = 0x08;
    public const ushort RelWheelHiRes = 0x0B, RelHWheelHiRes = 0x0C;

    public const ushort FfRumble = 0x50, FfGain = 0x60;
    public const ushort UiFfUpload = 1, UiFfErase = 2;

    public const ushort BusUsb = 0x03, BusVirtual = 0x06;
}

[StructLayout(LayoutKind.Sequential)]
internal struct InputId
{
    public ushort BusType, Vendor, Product, Version;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct UInputSetup
{
    public InputId Id;
    public fixed byte Name[80];
    public uint FfEffectsMax;
}

[StructLayout(LayoutKind.Sequential)]
internal struct InputAbsInfo
{
    public int Value, Minimum, Maximum, Fuzz, Flat, Resolution;
}

[StructLayout(LayoutKind.Sequential)]
internal struct UInputAbsSetup
{
    public ushort Code;
    public InputAbsInfo AbsInfo;
}

/// <summary>struct input_event on 64-bit Linux (16-byte timeval + type, code, value).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct InputEvent
{
    public long Seconds, Microseconds;
    public ushort Type, Code;
    public int Value;
}

/// <summary>struct ff_effect: only the header and the rumble member of the union are read.
/// The union is 8-byte aligned (ff_periodic_effect holds a pointer), hence offset 16.</summary>
[StructLayout(LayoutKind.Explicit, Size = 48)]
internal struct FfEffect
{
    [FieldOffset(0)] public ushort Type;
    [FieldOffset(2)] public short Id;
    [FieldOffset(10)] public ushort ReplayLength;
    [FieldOffset(12)] public ushort ReplayDelay;
    [FieldOffset(16)] public ushort StrongMagnitude;
    [FieldOffset(18)] public ushort WeakMagnitude;
}

[StructLayout(LayoutKind.Explicit, Size = 104)]
internal struct UInputFfUpload
{
    [FieldOffset(0)] public uint RequestId;
    [FieldOffset(4)] public int Retval;
    [FieldOffset(8)] public FfEffect Effect;
    [FieldOffset(56)] public FfEffect Old;
}

[StructLayout(LayoutKind.Sequential)]
internal struct UInputFfErase
{
    public uint RequestId;
    public int Retval;
    public uint EffectId;
}

/// <summary>ioctl numbers from linux/uinput.h, derived from the struct sizes above (64-bit only).</summary>
internal static class UInputIoctl
{
    private const uint Write = 1, Read = 2;
    private static nuint Ioc(uint dir, uint nr, int size) => (nuint)((dir << 30) | ((uint)size << 16) | ((uint)'U' << 8) | nr);

    public static readonly nuint DevCreate = Ioc(0, 1, 0);
    public static readonly nuint DevDestroy = Ioc(0, 2, 0);
    public static readonly nuint DevSetup = Ioc(Write, 3, Marshal.SizeOf<UInputSetup>());
    public static readonly nuint AbsSetup = Ioc(Write, 4, Marshal.SizeOf<UInputAbsSetup>());
    public static readonly nuint SetEvBit = Ioc(Write, 100, sizeof(int));
    public static readonly nuint SetKeyBit = Ioc(Write, 101, sizeof(int));
    public static readonly nuint SetRelBit = Ioc(Write, 102, sizeof(int));
    public static readonly nuint SetAbsBit = Ioc(Write, 103, sizeof(int));
    public static readonly nuint SetFfBit = Ioc(Write, 107, sizeof(int));
    public static readonly nuint SetPhys = Ioc(Write, 108, IntPtr.Size);
    public static readonly nuint BeginFfUpload = Ioc(Read | Write, 200, Marshal.SizeOf<UInputFfUpload>());
    public static readonly nuint EndFfUpload = Ioc(Write, 201, Marshal.SizeOf<UInputFfUpload>());
    public static readonly nuint BeginFfErase = Ioc(Read | Write, 202, Marshal.SizeOf<UInputFfErase>());
    public static readonly nuint EndFfErase = Ioc(Write, 203, Marshal.SizeOf<UInputFfErase>());
}

public sealed class UInputException(string message) : Exception(message);

/// <summary>One /dev/uinput device. Events are batched and written in a single syscall
/// followed by SYN_REPORT, so a full controller state costs one write.</summary>
internal sealed unsafe class UInputDevice : IDisposable
{
    public const string Path = "/dev/uinput";

    private readonly int _fd;
    private readonly object _writeGate = new();
    private InputEvent[] _batch = new InputEvent[32];
    private int _count;
    private int _disposed;

    public int Fd => _fd;

    private UInputDevice(int fd) => _fd = fd;

    public sealed record AbsAxis(ushort Code, int Min, int Max, int Fuzz = 0, int Flat = 0);

    public static UInputDevice Create(string name, InputId id, IEnumerable<ushort> keys, IEnumerable<AbsAxis> axes,
        IEnumerable<ushort> rel, bool rumble, string? phys = null)
    {
        int fd = Libc.Open(Path, Libc.O_RDWR | Libc.O_NONBLOCK | Libc.O_CLOEXEC);
        if (fd < 0)
        {
            int e = Libc.LastError;
            throw new UInputException(e is Libc.EACCES or Libc.EPERM
                ? "accès refusé à /dev/uinput (voir « joycon2-connect doctor »)"
                : e == Libc.ENOENT ? "/dev/uinput absent (module uinput non chargé)" : $"/dev/uinput : {Libc.ErrorText(e)}");
        }
        try
        {
            void Set(nuint request, int value, string what)
            {
                if (Libc.Ioctl(fd, request, value) < 0) throw new UInputException($"uinput {what} : {Libc.ErrorText(Libc.LastError)}");
            }

            var keyList = keys.ToList();
            var axisList = axes.ToList();
            var relList = rel.ToList();
            if (keyList.Count > 0) Set(UInputIoctl.SetEvBit, Ev.Key, "EV_KEY");
            foreach (var k in keyList) Set(UInputIoctl.SetKeyBit, k, "touche");
            if (axisList.Count > 0) Set(UInputIoctl.SetEvBit, Ev.Abs, "EV_ABS");
            foreach (var a in axisList) Set(UInputIoctl.SetAbsBit, a.Code, "axe");
            if (relList.Count > 0) Set(UInputIoctl.SetEvBit, Ev.Rel, "EV_REL");
            foreach (var r in relList) Set(UInputIoctl.SetRelBit, r, "axe relatif");
            if (rumble)
            {
                Set(UInputIoctl.SetEvBit, Ev.Ff, "EV_FF");
                Set(UInputIoctl.SetFfBit, Ev.FfRumble, "FF_RUMBLE");
            }
            if (phys is not null)
            {
                var bytes = Encoding.ASCII.GetBytes(phys + "\0");
                fixed (byte* p = bytes) Libc.Ioctl(fd, UInputIoctl.SetPhys, (nint)p);
            }

            foreach (var a in axisList)
            {
                var abs = new UInputAbsSetup
                {
                    Code = a.Code,
                    AbsInfo = new InputAbsInfo { Minimum = a.Min, Maximum = a.Max, Fuzz = a.Fuzz, Flat = a.Flat, Value = a.Min < 0 ? 0 : a.Min },
                };
                if (Libc.Ioctl(fd, UInputIoctl.AbsSetup, &abs) < 0) throw new UInputException($"uinput axe {a.Code} : {Libc.ErrorText(Libc.LastError)}");
            }

            var setup = new UInputSetup { Id = id, FfEffectsMax = rumble ? 16u : 0u };
            var nameBytes = Encoding.UTF8.GetBytes(name);
            int n = Math.Min(nameBytes.Length, 79);
            for (int i = 0; i < n; i++) setup.Name[i] = nameBytes[i];
            if (Libc.Ioctl(fd, UInputIoctl.DevSetup, &setup) < 0) throw new UInputException($"uinput setup : {Libc.ErrorText(Libc.LastError)}");
            if (Libc.Ioctl(fd, UInputIoctl.DevCreate, 0) < 0) throw new UInputException($"uinput create : {Libc.ErrorText(Libc.LastError)}");
            return new UInputDevice(fd);
        }
        catch
        {
            Libc.Close(fd);
            throw;
        }
    }

    /// <summary>Checks that /dev/uinput can be opened for writing, without creating a device.</summary>
    public static string? CheckAccess()
    {
        int fd = Libc.Open(Path, Libc.O_WRONLY | Libc.O_NONBLOCK | Libc.O_CLOEXEC);
        if (fd >= 0) { Libc.Close(fd); return null; }
        int e = Libc.LastError;
        return e == Libc.ENOENT ? "absent" : Libc.ErrorText(e);
    }

    // MARK: Writing

    public void Add(ushort type, ushort code, int value)
    {
        if (_count == _batch.Length) Array.Resize(ref _batch, _batch.Length * 2);
        _batch[_count++] = new InputEvent { Type = type, Code = code, Value = value };
    }

    /// <summary>Writes the batched events plus SYN_REPORT. Nothing is written for an empty batch.</summary>
    public bool Flush()
    {
        if (_count == 0) return true;
        Add(Ev.Syn, Ev.SynReport, 0);
        bool ok;
        lock (_writeGate)
        {
            fixed (InputEvent* p = _batch)
                ok = Volatile.Read(ref _disposed) == 0 && Libc.WriteAll(_fd, new ReadOnlySpan<byte>(p, _count * sizeof(InputEvent)));
        }
        _count = 0;
        return ok;
    }

    // MARK: Force feedback requests (read from the same fd)

    public bool TryReadEvent(out InputEvent ev, int timeoutMs)
    {
        ev = default;
        Span<byte> buffer = stackalloc byte[sizeof(InputEvent)];
        int n = Libc.ReadWithTimeout(_fd, buffer, timeoutMs);
        if (n != sizeof(InputEvent)) return false;
        ev = MemoryMarshal.Read<InputEvent>(buffer);
        return true;
    }

    /// <summary>Completes a UI_FF_UPLOAD request; returns the uploaded effect.</summary>
    public FfEffect? AcceptUpload(uint requestId)
    {
        var upload = new UInputFfUpload { RequestId = requestId };
        if (Libc.Ioctl(_fd, UInputIoctl.BeginFfUpload, &upload) < 0) return null;
        upload.Retval = upload.Effect.Type == Ev.FfRumble ? 0 : -22; // -EINVAL for anything but rumble
        Libc.Ioctl(_fd, UInputIoctl.EndFfUpload, &upload);
        return upload.Retval == 0 ? upload.Effect : null;
    }

    public uint? AcceptErase(uint requestId)
    {
        var erase = new UInputFfErase { RequestId = requestId };
        if (Libc.Ioctl(_fd, UInputIoctl.BeginFfErase, &erase) < 0) return null;
        erase.Retval = 0;
        Libc.Ioctl(_fd, UInputIoctl.EndFfErase, &erase);
        return erase.EffectId;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        lock (_writeGate)
        {
            Libc.Ioctl(_fd, UInputIoctl.DevDestroy, 0);
            Libc.Close(_fd);
        }
    }
}
