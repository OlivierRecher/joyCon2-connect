using System.Buffers.Binary;
using System.Text;

namespace JoyCon2.Core;

/// <summary>Little-endian readers that return 0 past the end instead of throwing.</summary>
internal static class LE
{
    public static byte U8(ReadOnlySpan<byte> d, int o) => o >= 0 && o < d.Length ? d[o] : (byte)0;
    public static ushort U16(ReadOnlySpan<byte> d, int o) => (ushort)(U8(d, o) | U8(d, o + 1) << 8);
    public static short I16(ReadOnlySpan<byte> d, int o) => unchecked((short)U16(d, o));
    public static uint U32(ReadOnlySpan<byte> d, int o) => (uint)(U16(d, o) | U16(d, o + 2) << 16);

    /// <summary>Two packed 12-bit values: x = v &amp; 0xFFF, y = v &gt;&gt; 12.</summary>
    public static (int X, int Y) Packed12(ReadOnlySpan<byte> d, int o)
    {
        int v = U8(d, o) | U8(d, o + 1) << 8 | U8(d, o + 2) << 16;
        return (v & 0xFFF, (v >> 12) & 0xFFF);
    }
}

public static class Hex
{
    public static string Of(ReadOnlySpan<byte> d) => Convert.ToHexString(d).ToLowerInvariant();
    public static byte[] Parse(string s) => Convert.FromHexString(s.Replace(" ", ""));
}

/// <summary>Switch 2 controller models, keyed by product id.</summary>
public enum ControllerModel : ushort
{
    JoyConRight = 0x2066,
    JoyConLeft = 0x2067,
    ProController = 0x2069,
    GameCube = 0x2073,
}

public static class ControllerModels
{
    public const ushort VendorId = 0x057E;
    public const ushort CompanyId = 0x0553;

    public static bool IsKnown(ushort pid) => Enum.IsDefined(typeof(ControllerModel), pid);

    public static string DisplayName(this ControllerModel m) => m switch
    {
        ControllerModel.JoyConLeft => "Joy-Con 2 (G)",
        ControllerModel.JoyConRight => "Joy-Con 2 (D)",
        ControllerModel.ProController => "Manette Pro 2",
        _ => "Manette GameCube",
    };

    public static bool IsJoyCon(this ControllerModel m) => m is ControllerModel.JoyConLeft or ControllerModel.JoyConRight;

    /// <summary>Feature mask for command 0x0C. 0xFF gives phantom ZL/ZR on Joy-Cons.</summary>
    public static byte FeatureFlags(this ControllerModel m) => m switch
    {
        ControllerModel.JoyConLeft or ControllerModel.JoyConRight => 0x37,
        ControllerModel.ProController => 0x2F,
        _ => 0x27,
    };

    public static Guid VibrationCharacteristic(this ControllerModel m) => m switch
    {
        ControllerModel.JoyConLeft => Switch2Gatt.VibrationJoyConLeft,
        ControllerModel.JoyConRight => Switch2Gatt.VibrationJoyConRight,
        ControllerModel.ProController => Switch2Gatt.VibrationPro,
        _ => Switch2Gatt.VibrationGameCube,
    };
}

public static class Switch2Gatt
{
    public static readonly Guid HidService = new("ab7de9be-89fe-49ad-828f-118f09df7fd0");
    public static readonly Guid InputReport = new("ab7de9be-89fe-49ad-828f-118f09df7fd2");
    public static readonly Guid CommandWrite = new("649d4ac9-8eb7-4e6c-af44-1ea54fe5f005");
    public static readonly Guid CommandResponse = new("c765a961-d9d8-4d36-a20a-5315b111836a");
    public static readonly Guid VibrationJoyConLeft = new("289326cb-a471-485d-a8f4-240c14f18241");
    public static readonly Guid VibrationJoyConRight = new("fa19b0fb-cd1f-46a7-84a1-bbb09e00c149");
    public static readonly Guid VibrationPro = new("cc483f51-9258-427d-a939-630c31f72b05");
    public static readonly Guid VibrationGameCube = new("3f8fb670-ab25-45bf-b540-38c72834d064");
}

public static class Switch2Memory
{
    public const uint DeviceInfo = 0x0001_3000;
    public const uint FactoryStick1 = 0x0001_30A8;
    public const uint FactoryStick2 = 0x0001_30E8;
    public const uint UserStick1 = 0x001F_C040;
    public const uint UserStick2 = 0x001F_C060;
}

/// <summary>Nintendo manufacturer data in a controller advertisement.</summary>
public sealed record Switch2Advertisement(ushort ProductId, ControllerModel Model, byte[]? HostAddress, bool IsWakeConsole)
{
    public bool IsPairingMode => HostAddress is null;

    public string? HostAddressString => HostAddress is null ? null : string.Join(":", HostAddress.Select(b => b.ToString("X2")));

    /// <summary>Parses the payload that follows the 2-byte company id (what WinRT hands over).</summary>
    public static Switch2Advertisement? Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 16 || LE.U16(d, 3) != ControllerModels.VendorId) return null;
        ushort pid = LE.U16(d, 5);
        if (!ControllerModels.IsKnown(pid)) return null;
        var raw = d.Slice(10, 6).ToArray();
        byte[]? host = raw.All(b => b == 0) ? null : raw.Reverse().ToArray();
        return new Switch2Advertisement(pid, (ControllerModel)pid, host, d[9] == 0x81);
    }

    public bool IsBondedTo(byte[]? hostBigEndian) =>
        hostBigEndian is not null && HostAddress is not null && HostAddress.AsSpan().SequenceEqual(hostBigEndian);
}

/// <summary>Builders for the 8-byte-header command protocol.</summary>
public static class Switch2Command
{
    public const byte TransportBle = 0x01;
    public const byte TransportUsb = 0x00;

    public static byte[] Frame(byte id, byte sub, ReadOnlySpan<byte> data = default, byte transport = TransportBle)
    {
        var o = new byte[8 + data.Length];
        o[0] = id; o[1] = 0x91; o[2] = transport; o[3] = sub; o[5] = (byte)data.Length;
        data.CopyTo(o.AsSpan(8));
        return o;
    }

    public static byte[] PlayerLeds(byte mask) => Frame(0x09, 0x07, [mask, 0, 0, 0, 0, 0, 0, 0]);

    public static byte LedMask(int player)
    {
        byte[] patterns = [0x01, 0x03, 0x07, 0x0F, 0x09, 0x05, 0x0D, 0x06];
        return patterns[Math.Max(0, player) % patterns.Length];
    }

    public static byte[] FeatureMask(byte flags) => Frame(0x0C, 0x02, [flags, 0, 0, 0]);
    public static byte[] FeatureEnable(byte flags) => Frame(0x0C, 0x04, [flags, 0, 0, 0]);
    public static byte[] VibrationSample(byte id) => Frame(0x0A, 0x02, [id, 0, 0, 0]);

    public static byte[] MemoryRead(uint address, byte length, byte transport = TransportBle)
    {
        Span<byte> p = stackalloc byte[8];
        p[0] = length; p[1] = 0x7E;
        BinaryPrimitives.WriteUInt32LittleEndian(p[4..], address);
        return Frame(0x02, 0x04, p, transport);
    }

    public static byte[] PairSetAddress(byte[] hostLE)
    {
        if (hostLE.Length != 6) throw new ArgumentException("6-byte address expected", nameof(hostLE));
        return Frame(0x15, 0x01, [0x00, 0x02, .. hostLE, .. hostLE]);
    }

    public static readonly byte[] PairingKeyA1 = [0xEA, 0xBD, 0x47, 0x13, 0x89, 0x35, 0x42, 0xC6, 0x79, 0xEE, 0x07, 0xF2, 0x53, 0x2C, 0x6C, 0x31];
    public static readonly byte[] PairingChallengeA2 = [0x40, 0xB0, 0x8A, 0x5F, 0xCD, 0x1F, 0x9B, 0x41, 0x12, 0x5C, 0xAC, 0xC6, 0x3F, 0x38, 0xA0, 0x73];

    public static byte[] PairKey() => Frame(0x15, 0x04, [0x00, .. PairingKeyA1]);
    public static byte[] PairChallenge() => Frame(0x15, 0x02, [0x00, .. PairingChallengeA2]);
    public static byte[] PairFinish() => Frame(0x15, 0x03, [0x00]);

    /// <summary>A 48-bit address as WinRT reports it (big-endian integer) → little-endian bytes.</summary>
    public static byte[] HostAddressLE(ulong address)
    {
        var o = new byte[6];
        for (int i = 0; i < 6; i++) o[i] = (byte)(address >> (8 * i));
        return o;
    }

    public static byte[]? HostAddressLE(string text)
    {
        var parts = text.Split(':', '-');
        if (parts.Length != 6) return null;
        try { return parts.Select(p => Convert.ToByte(p, 16)).Reverse().ToArray(); }
        catch (FormatException) { return null; }
    }
}

public sealed class CommandResponse
{
    public byte Id { get; }
    public byte Subcommand { get; }
    public byte Status { get; }
    public byte[] Payload { get; }

    private CommandResponse(byte id, byte sub, byte status, byte[] payload)
    {
        Id = id; Subcommand = sub; Status = status; Payload = payload;
    }

    public static CommandResponse? Parse(ReadOnlySpan<byte> d) =>
        d.Length < 8 ? null : new CommandResponse(d[0], d[3], d[1], d[8..].ToArray());

    public bool IsSuccess => Status == 0x01;

    public (uint Address, byte[] Bytes)? MemoryRead
    {
        get
        {
            if (Id != 0x02 || Subcommand != 0x04 || Payload.Length < 8) return null;
            int length = Payload[0];
            if (Payload.Length - 8 < length) return null;
            return (LE.U32(Payload, 4), Payload.AsSpan(8, length).ToArray());
        }
    }
}

/// <summary>Factory block at 0x013000.</summary>
public sealed record DeviceInfo(string SerialNumber, ushort VendorId, ushort ProductId,
    string BodyColor, string ButtonColor, string HighlightColor, string GripColor)
{
    public ControllerModel? Model => ControllerModels.IsKnown(ProductId) ? (ControllerModel)ProductId : null;

    public static DeviceInfo? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 0x25) return null;
        var serial = b.Slice(2, 16);
        int end = serial.IndexOf((byte)0);
        if (end >= 0) serial = serial[..end];
        string Rgb(ReadOnlySpan<byte> s, int o) => Hex.Of(s.Slice(o, 3));
        return new DeviceInfo(Encoding.UTF8.GetString(serial), LE.U16(b, 0x12), LE.U16(b, 0x14),
            Rgb(b, 0x19), Rgb(b, 0x1C), Rgb(b, 0x1F), Rgb(b, 0x22));
    }
}
