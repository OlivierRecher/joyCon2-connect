using System.Runtime.CompilerServices;
using System.Text.Json;
using JoyCon2.Core;

namespace JoyCon2.Core.Tests;

/// <summary>Replays protocol/test-vectors/*.json (tools/gen_test_vectors.py); the Swift suite replays the same files.</summary>
public class VectorTests
{
    private static string VectorsDir([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "protocol", "test-vectors"));

    private static JsonElement Load(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(VectorsDir(), name))).RootElement;

    private static byte[] H(JsonElement e) => Hex.Parse(e.GetString()!);
    private static int[] Ints(JsonElement e) => e.EnumerateArray().Select(x => x.GetInt32()).ToArray();
    private static double[] Doubles(JsonElement e) => e.EnumerateArray().Select(x => x.GetDouble()).ToArray();

    [Fact]
    public void Commands()
    {
        var built = new Dictionary<string, byte[]>
        {
            ["player_leds_p1"] = Switch2Command.PlayerLeds(0x01),
            ["player_leds_p4"] = Switch2Command.PlayerLeds(0x0F),
            ["feature_mask_joycon"] = Switch2Command.FeatureMask(ControllerModel.JoyConLeft.FeatureFlags()),
            ["feature_enable_joycon"] = Switch2Command.FeatureEnable(ControllerModel.JoyConRight.FeatureFlags()),
            ["feature_mask_pro"] = Switch2Command.FeatureMask(ControllerModel.ProController.FeatureFlags()),
            ["vibration_sample_connect"] = Switch2Command.VibrationSample(0x03),
            ["memory_read_info"] = Switch2Command.MemoryRead(Switch2Memory.DeviceInfo, 0x40),
            ["memory_read_stick1"] = Switch2Command.MemoryRead(Switch2Memory.FactoryStick1, 9),
            ["pair_set_address"] = Switch2Command.PairSetAddress(Switch2Command.HostAddressLE("11:22:33:44:55:66")!),
        };
        var v = Load("commands.json").EnumerateArray().ToList();
        Assert.Equal(built.Count, v.Count);
        foreach (var e in v)
            Assert.Equal(e.GetProperty("bytes").GetString(), Hex.Of(built[e.GetProperty("name").GetString()!]));
        Assert.Equal(Switch2Command.HostAddressLE("11:22:33:44:55:66"), Switch2Command.HostAddressLE(0x112233445566UL));
    }

    [Fact]
    public void Advertisements()
    {
        foreach (var e in Load("advertisements.json").EnumerateArray())
        {
            var adv = Switch2Advertisement.Parse(H(e.GetProperty("data")));
            if (!e.GetProperty("valid").GetBoolean()) { Assert.Null(adv); continue; }
            Assert.NotNull(adv);
            Assert.Equal(e.GetProperty("product_id").GetInt32(), adv!.ProductId);
            Assert.Equal(e.GetProperty("pairing").GetBoolean(), adv.IsPairingMode);
            Assert.Equal(e.GetProperty("wake").GetBoolean(), adv.IsWakeConsole);
            var host = e.GetProperty("host");
            Assert.Equal(host.ValueKind == JsonValueKind.Null ? null : host.GetString(), adv.HostAddressString);
        }
    }

    [Fact]
    public void DeviceInfoFromRealCapture()
    {
        var v = Load("memory.json").GetProperty("device_info");
        var r = CommandResponse.Parse(H(v.GetProperty("response")))!;
        Assert.True(r.IsSuccess);
        var read = r.MemoryRead!.Value;
        Assert.Equal(v.GetProperty("address").GetUInt32(), read.Address);
        var info = DeviceInfo.Parse(read.Bytes)!;
        Assert.Equal(v.GetProperty("serial").GetString(), info.SerialNumber);
        Assert.Equal(v.GetProperty("vendor_id").GetInt32(), info.VendorId);
        Assert.Equal(ControllerModel.JoyConRight, info.Model);
        Assert.Equal(v.GetProperty("body_color").GetString(), info.BodyColor);
        Assert.Equal(v.GetProperty("button_color").GetString(), info.ButtonColor);
        Assert.Equal(v.GetProperty("highlight_color").GetString(), info.HighlightColor);
        Assert.Equal(v.GetProperty("grip_color").GetString(), info.GripColor);
    }

    [Fact]
    public void FactoryCalibrationFromRealCapture()
    {
        var v = Load("memory.json").GetProperty("factory_block");
        var read = CommandResponse.Parse(H(v.GetProperty("response")))!.MemoryRead!.Value;
        int offset = v.GetProperty("stick1_offset").GetInt32();
        var bytes = read.Bytes.AsSpan(offset, 9).ToArray();
        Assert.Equal(v.GetProperty("stick1").GetString(), Hex.Of(bytes));
        var cal = StickCalibration.Parse(bytes)!;
        var e = v.GetProperty("calibration");
        Assert.Equal(Ints(e.GetProperty("center")), new[] { cal.CenterX, cal.CenterY });
        Assert.Equal(Ints(e.GetProperty("above")), new[] { cal.AboveX, cal.AboveY });
        Assert.Equal(Ints(e.GetProperty("below")), new[] { cal.BelowX, cal.BelowY });
        foreach (var s in v.GetProperty("samples").EnumerateArray())
        {
            var raw = Ints(s.GetProperty("raw"));
            var expected = Doubles(s.GetProperty("normalized"));
            var n = cal.Normalize(raw[0], raw[1]);
            Assert.Equal(expected[0], n.X, 9);
            Assert.Equal(expected[1], n.Y, 9);
        }
        var user = Load("memory.json").GetProperty("user_calibration_unset");
        var userRead = CommandResponse.Parse(H(user.GetProperty("response")))!.MemoryRead!.Value;
        Assert.Null(StickCalibration.ParseUserBlock(userRead.Bytes));
    }

    [Fact]
    public void InputReports()
    {
        foreach (var e in Load("input-reports.json").EnumerateArray())
        {
            var r = InputReport.Parse(H(e.GetProperty("data")));
            var x = e.GetProperty("expect");
            if (x.ValueKind == JsonValueKind.Null) { Assert.Null(r); continue; }
            Assert.NotNull(r);
            Assert.Equal(x.GetProperty("counter").GetUInt32(), r!.Counter);
            Assert.Equal(x.GetProperty("buttons").GetUInt32(), (uint)r.Buttons);
            Assert.Equal(Ints(x.GetProperty("left_stick")), new[] { r.LeftStickRaw.X, r.LeftStickRaw.Y });
            Assert.Equal(Ints(x.GetProperty("right_stick")), new[] { r.RightStickRaw.X, r.RightStickRaw.Y });
            Assert.Equal(Ints(x.GetProperty("mouse")), new int[] { r.MouseX, r.MouseY, r.MouseQuality, r.MouseDistance });
            Assert.Equal(Ints(x.GetProperty("mag")), new int[] { r.Magnetometer.X, r.Magnetometer.Y, r.Magnetometer.Z });
            Assert.Equal(x.GetProperty("battery_mv").GetInt32(), r.BatteryMillivolts);
            Assert.Equal(x.GetProperty("charge_state").GetInt32(), r.ChargeState);
            Assert.Equal(x.GetProperty("battery_current").GetInt32(), r.BatteryCurrent);
            Assert.Equal(x.GetProperty("motion_timestamp").GetUInt32(), r.MotionTimestamp);
            Assert.Equal(x.GetProperty("temperature_raw").GetInt32(), r.TemperatureRaw);
            Assert.Equal(Ints(x.GetProperty("accel")), new int[] { r.Accel.X, r.Accel.Y, r.Accel.Z });
            Assert.Equal(Ints(x.GetProperty("gyro")), new int[] { r.Gyro.X, r.Gyro.Y, r.Gyro.Z });
            Assert.Equal(Ints(x.GetProperty("triggers")), new int[] { r.LeftTriggerRaw, r.RightTriggerRaw });
        }
    }

    [Fact]
    public void Mapping()
    {
        var v = Load("mapping.json");
        var c = v.GetProperty("calibration");
        var center = Ints(c.GetProperty("center")); var above = Ints(c.GetProperty("above")); var below = Ints(c.GetProperty("below"));
        var cal = new StickCalibration(center[0], center[1], above[0], above[1], below[0], below[1]);
        StickValue Stick(JsonElement e) { var r = Ints(e); var n = cal.Normalize(r[0], r[1]); return new StickValue(n.X, n.Y); }
        CalibratedInput? Input(JsonElement reports, string key, ControllerModel? joyCon)
        {
            if (!reports.TryGetProperty(key, out var r)) return null;
            var b = (Switch2Buttons)r.GetProperty("buttons").GetUInt32();
            return joyCon switch
            {
                ControllerModel.JoyConRight => new CalibratedInput(b, Stick(r.GetProperty("right_stick")), StickValue.Zero),
                ControllerModel.JoyConLeft => new CalibratedInput(b, Stick(r.GetProperty("left_stick")), StickValue.Zero),
                _ => new CalibratedInput(b, Stick(r.GetProperty("left_stick")), Stick(r.GetProperty("right_stick"))),
            };
        }
        foreach (var e in v.GetProperty("cases").EnumerateArray())
        {
            var rep = e.GetProperty("reports");
            var s = e.GetProperty("mode").GetString() switch
            {
                "pro" => ControllerMapper.Full(Input(rep, "main", null)!.Value),
                "dual" => ControllerMapper.Dual(Input(rep, "left", ControllerModel.JoyConLeft), Input(rep, "right", ControllerModel.JoyConRight)),
                "single_left" => ControllerMapper.SingleLeft(Input(rep, "left", ControllerModel.JoyConLeft)!.Value),
                "single_right" => ControllerMapper.SingleRight(Input(rep, "right", ControllerModel.JoyConRight)!.Value),
                _ => throw new InvalidOperationException(),
            };
            var x = e.GetProperty("expect");
            Assert.Equal(x.GetProperty("buttons").GetUInt32(), (uint)s.Buttons);
            var l = Doubles(x.GetProperty("left_stick")); var r = Doubles(x.GetProperty("right_stick")); var t = Doubles(x.GetProperty("triggers"));
            Assert.Equal(l[0], s.LeftStick.X, 9); Assert.Equal(l[1], s.LeftStick.Y, 9);
            Assert.Equal(r[0], s.RightStick.X, 9); Assert.Equal(r[1], s.RightStick.Y, 9);
            Assert.Equal(t[0], s.LeftTrigger, 9); Assert.Equal(t[1], s.RightTrigger, 9);
        }
    }

    [Fact]
    public void StickShaping()
    {
        foreach (var e in Load("stick-shaping.json").EnumerateArray())
        {
            var i = Doubles(e.GetProperty("in")); var o = Doubles(e.GetProperty("out"));
            var s = new StickShaper(e.GetProperty("dead_zone").GetDouble(), e.GetProperty("rim").GetDouble()).Shape(i[0], i[1]);
            Assert.Equal(o[0], s.X, 9);
            Assert.Equal(o[1], s.Y, 9);
        }
    }

    [Fact]
    public void Rumble()
    {
        var v = Load("rumble.json");
        foreach (var s in v.GetProperty("subframes").EnumerateArray())
        {
            var b = HDRumble.Subframe((ushort)s.GetProperty("hf").GetInt32(), (ushort)s.GetProperty("ha").GetInt32(),
                (ushort)s.GetProperty("lf").GetInt32(), (ushort)s.GetProperty("la").GetInt32());
            Assert.Equal(s.GetProperty("bytes").GetString(), Hex.Of(b));
        }
        foreach (var p in v.GetProperty("packets").EnumerateArray())
        {
            var model = p.GetProperty("model").GetString() == "pro" ? ControllerModel.ProController : ControllerModel.JoyConLeft;
            var b = HDRumble.Packet((byte)p.GetProperty("seq").GetInt32(), p.GetProperty("low").GetDouble(), p.GetProperty("high").GetDouble(), model);
            Assert.Equal(p.GetProperty("bytes").GetString(), Hex.Of(b));
        }
    }

    private static GamepadState Pad(JsonElement s) => new(
        (PadButtons)s.GetProperty("buttons").GetUInt32(),
        new StickValue(s.GetProperty("lx").GetDouble(), s.GetProperty("ly").GetDouble()),
        new StickValue(s.GetProperty("rx").GetDouble(), s.GetProperty("ry").GetDouble()),
        s.GetProperty("lt").GetDouble(), s.GetProperty("rt").GetDouble());

    [Fact]
    public void DsuPacketAndMotion()
    {
        var v = Load("dsu.json");
        var m = v.GetProperty("motion");
        var a = Ints(m.GetProperty("accel_raw")); var g = Ints(m.GetProperty("gyro_raw"));
        var sample = MotionConverter.Convert(((short)a[0], (short)a[1], (short)a[2]), ((short)g[0], (short)g[1], (short)g[2]), 0);
        Assert.Equal(Doubles(m.GetProperty("accel_g")), new double[] { sample.AccelX, sample.AccelY, sample.AccelZ });
        Assert.Equal(Doubles(m.GetProperty("gyro_dps")), new double[] { sample.GyroPitch, sample.GyroYaw, sample.GyroRoll });

        var p = v.GetProperty("pad_packet");
        var info = new Dsu.SlotInfo((byte)p.GetProperty("slot").GetInt32(), true, true, H(p.GetProperty("mac")), (byte)p.GetProperty("battery").GetInt32());
        var packet = Dsu.PadDataResponse(p.GetProperty("server_id").GetUInt32(), info, p.GetProperty("packet_number").GetUInt32(),
            Pad(p.GetProperty("state")), sample with { TimestampMicros = p.GetProperty("timestamp_us").GetUInt64() });
        Assert.Equal(100, packet.Length);
        Assert.Equal(p.GetProperty("bytes").GetString(), Hex.Of(packet));
    }
}

public class BehaviourTests
{
    private static byte[] Request(uint type, byte[] body)
    {
        var d = new byte[20 + body.Length];
        "DSUC"u8.CopyTo(d);
        BitConverter.TryWriteBytes(d.AsSpan(4), (ushort)1001);
        BitConverter.TryWriteBytes(d.AsSpan(6), (ushort)(4 + body.Length));
        BitConverter.TryWriteBytes(d.AsSpan(12), 7u);
        BitConverter.TryWriteBytes(d.AsSpan(16), type);
        body.CopyTo(d, 20);
        BitConverter.TryWriteBytes(d.AsSpan(8), Crc32.Compute(d));
        return d;
    }

    [Fact]
    public void DsuRequests()
    {
        Assert.IsType<Dsu.VersionRequest>(Dsu.ParseRequest(Request(Dsu.TypeVersion, [])));
        Assert.Equal(new byte[] { 0, 3 }, Assert.IsType<Dsu.PortInfoRequest>(Dsu.ParseRequest(Request(Dsu.TypePortInfo, [2, 0, 0, 0, 0, 3]))).Slots);
        Assert.Equal((byte?)2, Assert.IsType<Dsu.PadDataRequest>(Dsu.ParseRequest(Request(Dsu.TypePadData, [1, 2, 0, 0, 0, 0, 0, 0]))).Slot);
        var bad = Request(Dsu.TypeVersion, []); bad[9] ^= 0xFF;
        Assert.Null(Dsu.ParseRequest(bad));
        Assert.Equal(22, Dsu.VersionResponse(1).Length);
        Assert.Equal(32, Dsu.PortInfoResponse(1, new Dsu.SlotInfo(0, false)).Length);
    }

    [Fact]
    public void Crc32MatchesZlib() => Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));

    [Fact]
    public void AdaptiveCalibratorLearnsCentre()
    {
        var c = new AdaptiveStickCalibrator(null);
        for (int i = 0; i < AdaptiveStickCalibrator.WindowSize; i++) c.Process(2100, 1990);
        Assert.Equal(2100, c.Calibration.CenterX);
        Assert.Equal(1990, c.Calibration.CenterY);
        Assert.Equal((0.0, 0.0), c.Process(2100, 1990));
    }

    [Fact]
    public void AdaptiveCalibratorWidensSpan()
    {
        var c = new AdaptiveStickCalibrator(new StickCalibration(2000, 2000, 1000, 1000, 1000, 1000));
        Assert.Equal(1, c.Process(3200, 2000).X);
        Assert.Equal(1200, c.Calibration.AboveX);
        Assert.Equal(0.5, c.Process(2600, 2000).X, 9);
    }

    [Fact]
    public void XInputReportMapping()
    {
        var s = new GamepadState(PadButtons.South | PadButtons.North | PadButtons.Up | PadButtons.Guide,
            new StickValue(1, -1), new StickValue(-0.5, 0.5), 1, 0.5);
        var x = XInputReport.From(s);
        Assert.Equal(XInputReport.A | XInputReport.Y | XInputReport.DpadUp | XInputReport.Guide, x.Buttons);
        Assert.Equal((short)32767, x.ThumbLX);
        Assert.Equal((short)-32767, x.ThumbLY);
        Assert.Equal((short)-16384, x.ThumbRX);
        Assert.Equal((byte)255, x.LeftTrigger);
        Assert.Equal((byte)128, x.RightTrigger);
    }

    [Fact]
    public void LabelLayoutSwapsFaceButtons()
    {
        Assert.Equal(PadButtons.East | PadButtons.LB, ControllerMapper.SwapToLabels(PadButtons.South | PadButtons.LB));
        Assert.Equal(PadButtons.West, ControllerMapper.SwapToLabels(PadButtons.North));
    }

    [Fact]
    public void OpticalMouseWrapsAndIgnoresLift()
    {
        var t = new OpticalMouseTracker();
        Assert.Null(t.Delta(65530, 10, 150));
        Assert.Equal((10, -2), t.Delta(4, 8, 150));
        Assert.Null(t.Delta(500, 8, 3100));
    }

    [Fact]
    public void BatteryGaugeInterpolates()
    {
        Assert.Equal(100, BatteryGauge.Percent(3700));
        Assert.Equal(50, BatteryGauge.Percent(3279));
        Assert.Equal(45, BatteryGauge.Percent(3261));
        Assert.Equal(0, BatteryGauge.Percent(2000));
    }
}
