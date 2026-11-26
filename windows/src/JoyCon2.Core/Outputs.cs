using System.Buffers.Binary;

namespace JoyCon2.Core;

/// <summary>HD-rumble packets (encoding from SDL's SDL_hidapi_switch2.c).</summary>
public static class HDRumble
{
    public const ushort HighFrequency = 0x187;
    public const ushort LowFrequency = 0x112;
    public const double MaxAmplitude16 = 29000;

    /// <summary>Bits 0-9 high freq, 10-19 high amp, 20-29 low freq, 30-39 low amp (top 10 bits of 16).</summary>
    public static byte[] Subframe(ushort hf, ushort ha, ushort lf, ushort la) =>
    [
        (byte)(hf & 0xFF),
        (byte)(((ha >> 4) & 0xFC) | ((hf >> 8) & 0x03)),
        (byte)((ha >> 12) | (lf << 4)),
        (byte)((la & 0xC0) | ((lf >> 4) & 0x3F)),
        (byte)(la >> 8),
    ];

    public static ushort Amplitude16(double strength) =>
        (ushort)Math.Round(Math.Clamp(strength, 0, 1) * MaxAmplitude16, MidpointRounding.AwayFromZero);

    public static byte[] Packet(byte sequence, double low, double high, ControllerModel model)
    {
        byte header = (byte)(0x50 | (sequence & 0x0F));
        if (model == ControllerModel.GameCube)
            return [0x00, header, Math.Max(low, high) > 0.05 ? (byte)0x01 : (byte)0x02, 0x00, 0x00];
        var sub = Subframe(HighFrequency, Amplitude16(high), LowFrequency, Amplitude16(low));
        byte[] group = [header, .. sub, .. sub, .. sub];
        return model == ControllerModel.ProController ? [0x00, .. group, .. group] : [0x00, .. group];
    }
}

/// <summary>Switch 2 IMU → DSU frame (signs verified against Dolphin by joycon2android).</summary>
public static class MotionConverter
{
    public const float GPerLsb = 1f / 4096f;
    public const float DpsPerLsb = 2000f / 32768f;

    public static MotionSample Convert((short X, short Y, short Z) a, (short X, short Y, short Z) g, ulong timestampMicros) =>
        new(-a.X * GPerLsb, -a.Z * GPerLsb, a.Y * GPerLsb, g.X * DpsPerLsb, -g.Z * DpsPerLsb, g.Y * DpsPerLsb, timestampMicros);
}

/// <summary>Learns the gyro's resting offset whenever the controller stays still.</summary>
public sealed class GyroBiasCalibrator(int windowSize = 200, int maxSpread = 40)
{
    private int _count;
    private long _sx, _sy, _sz;
    private int _minX, _minY, _minZ, _maxX, _maxY, _maxZ;
    public (int X, int Y, int Z) Bias { get; private set; }

    public (short X, short Y, short Z) Process((short X, short Y, short Z) g)
    {
        if (_count == 0)
        {
            _minX = _maxX = g.X; _minY = _maxY = g.Y; _minZ = _maxZ = g.Z; _sx = _sy = _sz = 0;
        }
        else
        {
            _minX = Math.Min(_minX, g.X); _maxX = Math.Max(_maxX, g.X);
            _minY = Math.Min(_minY, g.Y); _maxY = Math.Max(_maxY, g.Y);
            _minZ = Math.Min(_minZ, g.Z); _maxZ = Math.Max(_maxZ, g.Z);
        }
        _sx += g.X; _sy += g.Y; _sz += g.Z;
        if (++_count >= windowSize)
        {
            if (Math.Max(_maxX - _minX, Math.Max(_maxY - _minY, _maxZ - _minZ)) <= maxSpread)
                Bias = ((int)(_sx / _count), (int)(_sy / _count), (int)(_sz / _count));
            _count = 0;
        }
        static short C(int v) => (short)Math.Clamp(v, short.MinValue, short.MaxValue);
        return (C(g.X - Bias.X), C(g.Y - Bias.Y), C(g.Z - Bias.Z));
    }
}

/// <summary>Joy-Con 2 optical sensor counters → pointer deltas.</summary>
public sealed class OpticalMouseTracker
{
    private (ushort X, ushort Y)? _last;
    public ushort LiftThreshold { get; set; } = 1000;

    public (int Dx, int Dy)? Delta(ushort x, ushort y, ushort distance)
    {
        var last = _last;
        _last = (x, y);
        if (distance >= LiftThreshold || last is null) return null;
        return (unchecked((short)(ushort)(x - last.Value.X)), unchecked((short)(ushort)(y - last.Value.Y)));
    }

    public void Reset() => _last = null;
}

/// <summary>cemuhook / DSU protocol (https://v1993.github.io/cemuhook-protocol/).</summary>
public static class Dsu
{
    public const int DefaultPort = 26760;
    public const ushort ProtocolVersion = 1001;
    public const int SlotCount = 4;
    public const uint TypeVersion = 0x100000, TypePortInfo = 0x100001, TypePadData = 0x100002;

    public sealed record SlotInfo(byte Slot, bool Connected, bool HasGyro = true, byte[]? Mac = null, byte Battery = 0)
    {
        public static byte BatteryByte(int percent, bool charging) => charging
            ? (byte)(percent >= 100 ? 0xEF : 0xEE)
            : (byte)(percent switch { >= 90 => 0x05, >= 70 => 0x04, >= 40 => 0x03, >= 15 => 0x02, _ => 0x01 });
    }

    public abstract record Request;
    public sealed record VersionRequest : Request;
    public sealed record PortInfoRequest(byte[] Slots) : Request;
    /// <summary>Slot null = all slots.</summary>
    public sealed record PadDataRequest(byte? Slot) : Request;

    public static Request? ParseRequest(ReadOnlySpan<byte> d)
    {
        if (d.Length < 20 || !d[..4].SequenceEqual("DSUC"u8)) return null;
        int length = LE.U16(d, 6);
        if (d.Length < 16 + length) return null;
        var copy = d[..(16 + length)].ToArray();
        uint crc = LE.U32(copy, 8);
        copy[8] = copy[9] = copy[10] = copy[11] = 0;
        if (Crc32.Compute(copy) != crc) return null;
        switch (LE.U32(d, 16))
        {
            case TypeVersion: return new VersionRequest();
            case TypePortInfo:
                int count = Math.Clamp(unchecked((int)LE.U32(d, 20)), 0, 4);
                var slots = new List<byte>(count);
                for (int i = 0; i < count; i++) { byte s = LE.U8(d, 24 + i); if (s < 4) slots.Add(s); }
                return new PortInfoRequest(slots.ToArray());
            case TypePadData:
                return (LE.U8(d, 20) & 0x01) != 0 ? new PadDataRequest(LE.U8(d, 21)) : new PadDataRequest(null);
            default: return null;
        }
    }

    public static byte[] VersionResponse(uint serverId)
    {
        var p = Header(serverId, TypeVersion, 22);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(20), ProtocolVersion);
        return Seal(p);
    }

    public static byte[] PortInfoResponse(uint serverId, SlotInfo info)
    {
        var p = Header(serverId, TypePortInfo, 32);
        WriteSlot(p, info);
        return Seal(p);
    }

    public static byte[] PadDataResponse(uint serverId, SlotInfo info, uint packetNumber, GamepadState s, MotionSample m)
    {
        var p = Header(serverId, TypePadData, 100);
        WriteSlot(p, info);
        p[31] = (byte)(info.Connected ? 1 : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(32), packetNumber);
        var b = s.Buttons;
        byte b1 = 0, b2 = 0;
        if (b.HasFlag(PadButtons.Left)) b1 |= 0x80;
        if (b.HasFlag(PadButtons.Down)) b1 |= 0x40;
        if (b.HasFlag(PadButtons.Right)) b1 |= 0x20;
        if (b.HasFlag(PadButtons.Up)) b1 |= 0x10;
        if (b.HasFlag(PadButtons.Start)) b1 |= 0x08;
        if (b.HasFlag(PadButtons.RS)) b1 |= 0x04;
        if (b.HasFlag(PadButtons.LS)) b1 |= 0x02;
        if (b.HasFlag(PadButtons.Back)) b1 |= 0x01;
        if (b.HasFlag(PadButtons.West)) b2 |= 0x80;
        if (b.HasFlag(PadButtons.South)) b2 |= 0x40;
        if (b.HasFlag(PadButtons.East)) b2 |= 0x20;
        if (b.HasFlag(PadButtons.North)) b2 |= 0x10;
        if (b.HasFlag(PadButtons.RB)) b2 |= 0x08;
        if (b.HasFlag(PadButtons.LB)) b2 |= 0x04;
        if (s.RightTrigger > 0.5) b2 |= 0x02;
        if (s.LeftTrigger > 0.5) b2 |= 0x01;
        p[36] = b1; p[37] = b2;
        p[38] = (byte)(b.HasFlag(PadButtons.Guide) ? 1 : 0);
        p[39] = (byte)(b.HasFlag(PadButtons.Share) ? 1 : 0);
        p[40] = StickByte(s.LeftStick.X); p[41] = StickByte(s.LeftStick.Y);
        p[42] = StickByte(s.RightStick.X); p[43] = StickByte(s.RightStick.Y);
        PadButtons[] analog = [PadButtons.Left, PadButtons.Down, PadButtons.Right, PadButtons.Up, PadButtons.West,
            PadButtons.South, PadButtons.East, PadButtons.North, PadButtons.RB, PadButtons.LB];
        for (int i = 0; i < analog.Length; i++) p[44 + i] = (byte)(b.HasFlag(analog[i]) ? 0xFF : 0);
        p[54] = (byte)Math.Round(Math.Clamp(s.RightTrigger, 0, 1) * 255, MidpointRounding.AwayFromZero);
        p[55] = (byte)Math.Round(Math.Clamp(s.LeftTrigger, 0, 1) * 255, MidpointRounding.AwayFromZero);
        BinaryPrimitives.WriteUInt64LittleEndian(p.AsSpan(68), m.TimestampMicros);
        float[] f = [m.AccelX, m.AccelY, m.AccelZ, m.GyroPitch, m.GyroYaw, m.GyroRoll];
        for (int i = 0; i < f.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(76 + 4 * i), f[i]);
        return Seal(p);
    }

    public static byte StickByte(double v) =>
        (byte)Math.Clamp(Math.Round(128 + Math.Clamp(v, -1, 1) * 127, MidpointRounding.AwayFromZero), 0, 255);

    private static byte[] Header(uint serverId, uint type, int size)
    {
        var p = new byte[size];
        "DSUS"u8.CopyTo(p);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4), ProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(6), (ushort)(size - 16));
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), serverId);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(16), type);
        return p;
    }

    private static void WriteSlot(byte[] p, SlotInfo info)
    {
        p[20] = info.Slot;
        p[21] = (byte)(info.Connected ? 2 : 0);
        p[22] = (byte)(info.Connected ? (info.HasGyro ? 2 : 1) : 0);
        p[23] = (byte)(info.Connected ? 2 : 0);
        if (info.Mac is { Length: 6 }) info.Mac.CopyTo(p, 24);
        p[30] = info.Connected ? info.Battery : (byte)0;
    }

    private static byte[] Seal(byte[] p)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), Crc32.Compute(p));
        return p;
    }
}

/// <summary>zlib-compatible CRC-32.</summary>
public static class Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static uint Compute(ReadOnlySpan<byte> d)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in d) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
