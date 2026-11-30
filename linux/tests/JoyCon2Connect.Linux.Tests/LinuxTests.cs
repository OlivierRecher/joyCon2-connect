using System.Runtime.InteropServices;
using JoyCon2.Core;
using JoyCon2Connect.Linux.Bluetooth;
using JoyCon2Connect.Linux.Control;
using JoyCon2Connect.Linux.Native;
using JoyCon2Connect.Linux.Output;
using JoyCon2Connect.Linux.Services;
using Xunit.Abstractions;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

namespace JoyCon2Connect.Linux.Tests;

public class UInputLayoutTests
{
    // Reference values printed by a C program built against linux/uinput.h (x86-64, kernel headers 7.3).
    [Fact]
    public void StructSizesMatchKernelHeaders()
    {
        Assert.Equal(92, Marshal.SizeOf<UInputSetup>());
        Assert.Equal(28, Marshal.SizeOf<UInputAbsSetup>());
        Assert.Equal(24, Marshal.SizeOf<InputEvent>());
        Assert.Equal(48, Marshal.SizeOf<FfEffect>());
        Assert.Equal(104, Marshal.SizeOf<UInputFfUpload>());
        Assert.Equal(12, Marshal.SizeOf<UInputFfErase>());
        Assert.Equal(4, (int)Marshal.OffsetOf<UInputAbsSetup>(nameof(UInputAbsSetup.AbsInfo)));
    }

    [Fact]
    public void IoctlNumbersMatchKernelHeaders()
    {
        Assert.Equal((nuint)0x405C5503, UInputIoctl.DevSetup);
        Assert.Equal((nuint)0x401C5504, UInputIoctl.AbsSetup);
        Assert.Equal((nuint)0x40045564, UInputIoctl.SetEvBit);
        Assert.Equal((nuint)0x40045565, UInputIoctl.SetKeyBit);
        Assert.Equal((nuint)0x40045566, UInputIoctl.SetRelBit);
        Assert.Equal((nuint)0x40045567, UInputIoctl.SetAbsBit);
        Assert.Equal((nuint)0x4004556B, UInputIoctl.SetFfBit);
        Assert.Equal((nuint)0x4008556C, UInputIoctl.SetPhys);
        Assert.Equal((nuint)0x5501, UInputIoctl.DevCreate);
        Assert.Equal((nuint)0x5502, UInputIoctl.DevDestroy);
        Assert.Equal((nuint)0xC06855C8, UInputIoctl.BeginFfUpload);
        Assert.Equal((nuint)0x406855C9, UInputIoctl.EndFfUpload);
        Assert.Equal((nuint)0xC00C55CA, UInputIoctl.BeginFfErase);
        Assert.Equal((nuint)0x400C55CB, UInputIoctl.EndFfErase);
    }
}

public class EvdevMappingTests
{
    [Fact]
    public void FaceButtonsFollowXpad()
    {
        // Positional pad: South = Xbox A, West = Xbox X (BTN_X), North = Xbox Y (BTN_Y).
        var s = EvdevPadState.From(new GamepadState(PadButtons.South | PadButtons.West, default, default, 0, 0));
        Assert.True(s.A);
        Assert.True(s.X);
        Assert.False(s.B);
        Assert.False(s.Y);
        s = EvdevPadState.From(new GamepadState(PadButtons.North | PadButtons.East | PadButtons.Guide | PadButtons.Back, default, default, 0, 0));
        Assert.True(s.Y);
        Assert.True(s.B);
        Assert.True(s.Guide);
        Assert.True(s.Back);
    }

    [Fact]
    public void SticksTriggersAndHat()
    {
        var s = EvdevPadState.From(new GamepadState(PadButtons.Up | PadButtons.Right,
            new StickValue(1, 1), new StickValue(-1, -0.5), 1, 0.5));
        Assert.Equal(32767, s.LX);
        Assert.Equal(-32767, s.LY);   // up is negative on evdev
        Assert.Equal(-32767, s.RX);
        Assert.Equal(16384, s.RY);
        Assert.Equal(255, s.LT);
        Assert.Equal(128, s.RT);
        Assert.Equal(1, s.HatX);
        Assert.Equal(-1, s.HatY);
        Assert.Equal(0, EvdevPadState.From(default).LY);
    }
}

public class BlueZValueTests
{
    [Fact]
    public void AddressesFromObjectPaths()
    {
        Assert.Equal(0x74_84_69_D9_1E_60UL, BlueZValues.AddressFromPath("/org/bluez/hci0/dev_74_84_69_D9_1E_60"));
        Assert.Equal(0x74_84_69_D9_1E_60UL, BlueZValues.AddressFromPath("/org/bluez/hci0/dev_74_84_69_D9_1E_60/service0010/char0012"));
        Assert.Null(BlueZValues.AddressFromPath("/org/bluez/hci0"));
        Assert.Equal("/org/bluez/hci1/dev_AA_BB_CC_DD_EE_FF", BlueZValues.DevicePath("/org/bluez/hci1/dev_AA_BB_CC_DD_EE_FF/service0010"));
        Assert.Equal("74:84:69:D9:1E:60", BlueZValues.FormatAddress(0x74_84_69_D9_1E_60UL));
    }

    [Fact]
    public void HostAddressFromAdapterString()
    {
        // BlueZ gives "14:AC:60:BB:B1:02"; the controller wants it least significant byte first.
        Assert.Equal(new byte[] { 0x02, 0xB1, 0xBB, 0x60, 0xAC, 0x14 }, Switch2Command.HostAddressLE("14:AC:60:BB:B1:02"));
    }
}

public class SelectorTests
{
    private static readonly IReadOnlyList<PlayerSnapshot> Players =
    [
        new(0, PadLayout.Dual,
        [
            new(0xAA, ControllerModel.JoyConLeft, null, 80, false, 60, true, null, false, true),
            new(0xBB, ControllerModel.JoyConRight, null, 75, false, 60, true, null, false, true),
        ], default, true),
        new(1, PadLayout.Full, [new(0xCC, ControllerModel.ProController, null, 50, true, 60, true, null, false, true)], default, true),
    ];

    [Theory]
    [InlineData("1g", 0xAAUL)]
    [InlineData("1D", 0xBBUL)]
    [InlineData("1l", 0xAAUL)]
    [InlineData("2", 0xCCUL)]
    [InlineData("00:00:00:00:00:CC", 0xCCUL)]
    public void ResolvesMembers(string selector, ulong expected) =>
        Assert.Equal(expected, StatusText.ResolveMember(Players, selector).Address);

    [Theory]
    [InlineData("1")]   // a pair needs a side
    [InlineData("3")]
    [InlineData("2g")]
    [InlineData("x")]
    public void RejectsAmbiguousOrUnknown(string selector)
    {
        var (address, error) = StatusText.ResolveMember(Players, selector);
        Assert.Null(address);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void StatusListsSelectors()
    {
        var text = StatusText.Format(Players, "Prêt", "14:AC:60:BB:B1:02", "Xbox 360", "127.0.0.1:26760");
        Assert.Contains("Joueur 1 — paire de Joy-Con 2", text);
        Assert.Contains("1g  Joy-Con 2 (G)", text);
        Assert.Contains("2   Manette Pro 2", text);
        Assert.Contains("(en charge)", text);
    }
}

public class SettingsTests
{
    [Fact]
    public void KeysParseAndValidate()
    {
        var s = new AppSettings();
        var layout = AppSettings.Keys.Single(k => k.Name == "nintendo-layout");
        Assert.True(layout.Set(s, "oui")!.NintendoLayout);
        Assert.Null(layout.Set(s, "peut-être"));
        var dead = AppSettings.Keys.Single(k => k.Name == "dead-zone");
        Assert.Equal(0.12, dead.Set(s, "0,12")!.DeadZone, 3);
        Assert.Null(dead.Set(s, "0.9"));
    }
}

/// <summary>Creates a real virtual pad through /dev/uinput and reads it back through evdev, as a
/// game would. Returns early (passes) where uinput or /dev/input is not accessible, e.g. in CI.</summary>
public unsafe class VirtualPadIntegrationTests(ITestOutputHelper output)
{
    private const nuint EVIOCSFF = 0x40304580;   // _IOW('E', 0x80, struct ff_effect)
    private const nuint EVIOCGID = 0x80084502;   // _IOR('E', 0x02, struct input_id)

    private static string? FindEventNode(string phys)
    {
        string? current = null;
        foreach (var line in File.ReadAllLines("/proc/bus/input/devices"))
        {
            if (line.StartsWith("P: Phys=", StringComparison.Ordinal)) current = line[8..];
            if (line.StartsWith("H: Handlers=", StringComparison.Ordinal) && current == phys)
                return line.Split(' ', '=').FirstOrDefault(t => t.StartsWith("event", StringComparison.Ordinal)) is { } ev ? $"/dev/input/{ev}" : null;
        }
        return null;
    }

    [Fact]
    public void ButtonsSticksAndRumbleRoundTrip()
    {
        if (UInputDevice.CheckAccess() is { } denied) { output.WriteLine($"ignoré : /dev/uinput {denied}"); return; }
        var rumble = new List<(double Strong, double Weak)>();
        using var pad = VirtualPad.TryCreate(7, (s, w) => { lock (rumble) rumble.Add((s, w)); });
        Assert.NotNull(pad);

        string? node = null;
        for (int i = 0; i < 50 && node is null; i++) { Thread.Sleep(20); node = FindEventNode("joycon2-connect/player8"); }
        Assert.NotNull(node);
        int fd = -1;
        for (int i = 0; i < 50 && fd < 0; i++) { fd = Libc.Open(node!, Libc.O_RDWR | Libc.O_NONBLOCK | Libc.O_CLOEXEC); if (fd < 0) Thread.Sleep(20); }
        if (fd < 0) { output.WriteLine($"ignoré : {node} illisible (groupe input ?)"); return; }
        try
        {
            var id = new InputId();
            Assert.True(Libc.Ioctl(fd, EVIOCGID, &id) >= 0);
            Assert.Equal((ushort)0x045E, id.Vendor);
            Assert.Equal((ushort)0x028E, id.Product);
            Assert.Equal((ushort)0x0003, id.BusType);

            pad!.Send(new GamepadState(PadButtons.South | PadButtons.West, new StickValue(0, 1), default, 1, 0));
            var seen = new Dictionary<(ushort, ushort), int>();
            var buffer = new byte[sizeof(InputEvent)];
            for (int i = 0; i < 64; i++)
            {
                if (Libc.ReadWithTimeout(fd, buffer, 200) != buffer.Length) break;
                var ev = MemoryMarshal.Read<InputEvent>(buffer);
                if (ev.Type == Ev.Syn) break;
                seen[(ev.Type, ev.Code)] = ev.Value;
            }
            Assert.Equal(1, seen[(Ev.Key, Ev.BtnA)]);
            Assert.Equal(1, seen[(Ev.Key, Ev.BtnX)]);
            Assert.Equal(-32767, seen[(Ev.Abs, Ev.AbsY)]);
            Assert.Equal(255, seen[(Ev.Abs, Ev.AbsZ)]);

            // A game uploads a rumble effect and plays it, as SDL does.
            var effect = new FfEffect { Type = Ev.FfRumble, Id = -1, ReplayLength = 1000, StrongMagnitude = 0xFFFF, WeakMagnitude = 0x8000 };
            Assert.True(Libc.Ioctl(fd, EVIOCSFF, &effect) >= 0, $"EVIOCSFF: {Libc.ErrorText(Libc.LastError)}");
            Assert.True(effect.Id >= 0);
            var play = new InputEvent { Type = Ev.Ff, Code = (ushort)effect.Id, Value = 1 };
            Assert.True(Libc.WriteAll(fd, new ReadOnlySpan<byte>(&play, sizeof(InputEvent))));
            for (int i = 0; i < 50; i++)
            {
                lock (rumble) if (rumble.Any(r => r.Strong > 0.99)) break;
                Thread.Sleep(20);
            }
            lock (rumble)
            {
                var r = Assert.Single(rumble, r => r.Strong > 0.99);
                Assert.Equal(0x8000 / 65535.0, r.Weak, 3);
            }
            var stop = new InputEvent { Type = Ev.Ff, Code = (ushort)effect.Id, Value = 0 };
            Libc.WriteAll(fd, new ReadOnlySpan<byte>(&stop, sizeof(InputEvent)));
            for (int i = 0; i < 50; i++)
            {
                lock (rumble) if (rumble[^1] == (0, 0)) break;
                Thread.Sleep(20);
            }
            lock (rumble) Assert.Equal((0.0, 0.0), rumble[^1]);
            output.WriteLine($"vérifié sur {node} : identité 045E:028E, boutons, axes, vibration");
        }
        finally { Libc.Close(fd); }
    }
}
