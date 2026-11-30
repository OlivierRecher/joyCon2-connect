using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace JoyCon2Connect.Linux.Bluetooth;

public static class BlueZNames
{
    public const string Service = "org.bluez";
    public const string Adapter = "org.bluez.Adapter1";
    public const string Device = "org.bluez.Device1";
    public const string GattService = "org.bluez.GattService1";
    public const string GattCharacteristic = "org.bluez.GattCharacteristic1";
    public const string Properties = "org.freedesktop.DBus.Properties";
    public const string ObjectManager = "org.freedesktop.DBus.ObjectManager";
}

/// <summary>Object path → interface → properties, as GetManagedObjects returns it.</summary>
public sealed class ManagedObjects : Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>>;

public delegate void ArgumentWriter(ref MessageWriter writer);

/// <summary>Minimal BlueZ client on the system bus: method calls, properties and the three
/// signals the app needs (InterfacesAdded/Removed, PropertiesChanged), plus bluetoothd restarts.
/// Signal handlers run on the D-Bus reader thread and must not block.</summary>
public sealed class BlueZClient : IDisposable
{
    public DBusConnection Bus { get; }

    public event Action<string, string, Dictionary<string, VariantValue>>? PropertiesChanged;
    public event Action<string, Dictionary<string, Dictionary<string, VariantValue>>>? InterfacesAdded;
    public event Action<string, string[]>? InterfacesRemoved;
    /// <summary>bluetoothd appeared (true) or vanished (false) on the bus.</summary>
    public event Action<bool>? ServiceChanged;

    private readonly List<IDisposable> _subscriptions = [];

    private BlueZClient(DBusConnection bus) => Bus = bus;

    public static async Task<BlueZClient> ConnectAsync()
    {
        var bus = new DBusConnection(DBusAddress.System ?? "unix:path=/var/run/dbus/system_bus_socket");
        await bus.ConnectAsync();
        var client = new BlueZClient(bus);
        await client.SubscribeAsync();
        return client;
    }

    private async Task SubscribeAsync()
    {
        _subscriptions.Add(await Bus.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = BlueZNames.Properties, Member = "PropertiesChanged", PathNamespace = "/org/bluez" },
            static (m, _) =>
            {
                var r = m.GetBodyReader();
                string iface = r.ReadString();
                var changed = r.ReadDictionaryOfStringToVariantValue();
                return (m.PathAsString ?? "", iface, changed);
            },
            n => { if (n.HasValue) PropertiesChanged?.Invoke(n.Value.Item1, n.Value.iface, n.Value.changed); },
            emitOnCapturedContext: false));

        _subscriptions.Add(await Bus.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = BlueZNames.ObjectManager, Member = "InterfacesAdded", Path = "/" },
            static (m, _) =>
            {
                var r = m.GetBodyReader();
                string path = r.ReadObjectPathAsString();
                return (path, ReadInterfaces(ref r));
            },
            n => { if (n.HasValue && n.Value.path.StartsWith("/org/bluez/", StringComparison.Ordinal)) InterfacesAdded?.Invoke(n.Value.path, n.Value.Item2); },
            emitOnCapturedContext: false));

        _subscriptions.Add(await Bus.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = BlueZNames.ObjectManager, Member = "InterfacesRemoved", Path = "/" },
            static (m, _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadObjectPathAsString(), r.ReadArrayOfString());
            },
            n => { if (n.HasValue && n.Value.Item1.StartsWith("/org/bluez/", StringComparison.Ordinal)) InterfacesRemoved?.Invoke(n.Value.Item1, n.Value.Item2); },
            emitOnCapturedContext: false));

        _subscriptions.Add(await Bus.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged", Arg0 = BlueZNames.Service },
            static (m, _) =>
            {
                var r = m.GetBodyReader();
                r.ReadString();
                r.ReadString();
                return r.ReadString();
            },
            n => { if (n.HasValue) ServiceChanged?.Invoke(!string.IsNullOrEmpty(n.Value)); },
            emitOnCapturedContext: false));
    }

    private static Dictionary<string, Dictionary<string, VariantValue>> ReadInterfaces(ref Reader r)
    {
        var result = new Dictionary<string, Dictionary<string, VariantValue>>();
        var end = r.ReadDictionaryStart();
        while (r.HasNext(end))
        {
            string iface = r.ReadString();
            result[iface] = r.ReadDictionaryOfStringToVariantValue();
        }
        return result;
    }

    // MARK: Calls

    private MessageBuffer Build(string path, string iface, string member, string? signature, ArgumentWriter? args) =>
        DBusCall.Build(Bus, BlueZNames.Service, path, iface, member, signature, args);

    public Task CallAsync(string path, string iface, string member, string? signature = null, ArgumentWriter? args = null) =>
        Bus.CallMethodAsync(Build(path, iface, member, signature, args));

    public Task<T> CallAsync<T>(string path, string iface, string member, MessageValueReader<T> reader,
        string? signature = null, ArgumentWriter? args = null) =>
        Bus.CallMethodAsync(Build(path, iface, member, signature, args), reader);

    public Task<ManagedObjects> GetManagedObjectsAsync() =>
        CallAsync("/", BlueZNames.ObjectManager, "GetManagedObjects", static (m, _) =>
        {
            var r = m.GetBodyReader();
            var result = new ManagedObjects();
            var end = r.ReadDictionaryStart();
            while (r.HasNext(end))
            {
                string path = r.ReadObjectPathAsString();
                result[path] = ReadInterfaces(ref r);
            }
            return result;
        });

    public Task<VariantValue> GetPropertyAsync(string path, string iface, string name) =>
        CallAsync(path, BlueZNames.Properties, "Get", static (m, _) => m.GetBodyReader().ReadVariantValue(), "ss",
            (ref MessageWriter w) => { w.WriteString(iface); w.WriteString(name); });

    public Task SetPropertyAsync(string path, string iface, string name, VariantValue value) =>
        CallAsync(path, BlueZNames.Properties, "Set", "ssv",
            (ref MessageWriter w) => { w.WriteString(iface); w.WriteString(name); w.WriteVariant(value); });

    /// <summary>GattCharacteristic1.AcquireNotify / AcquireWrite: a socket for one characteristic,
    /// one datagram per value, without a D-Bus round-trip per report.</summary>
    public Task<(SafeFileHandle Fd, ushort Mtu)> AcquireAsync(string characteristicPath, string method) =>
        CallAsync(characteristicPath, BlueZNames.GattCharacteristic, method, static (m, _) =>
        {
            var r = m.GetBodyReader();
            var fd = r.ReadHandle<SafeFileHandle>()!;
            return (fd, r.ReadUInt16());
        }, "a{sv}", (ref MessageWriter w) => w.WriteDictionary(new Dictionary<string, VariantValue>()));

    public Task WriteValueAsync(string characteristicPath, byte[] value, bool withoutResponse) =>
        CallAsync(characteristicPath, BlueZNames.GattCharacteristic, "WriteValue", "aya{sv}", (ref MessageWriter w) =>
        {
            w.WriteArray(value);
            w.WriteDictionary(new Dictionary<string, VariantValue> { ["type"] = withoutResponse ? "command" : "request" });
        });

    public void Dispose()
    {
        foreach (var s in _subscriptions) { try { s.Dispose(); } catch { } }
        Bus.Dispose();
    }
}

public static class DBusCall
{
    public static MessageBuffer Build(DBusConnection bus, string destination, string path, string iface, string member,
        string? signature = null, ArgumentWriter? args = null)
    {
        var w = bus.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(destination, path, iface, member, signature, MessageFlags.None);
            args?.Invoke(ref w);
            return w.CreateMessage();
        }
        finally { w.Dispose(); }
    }
}

/// <summary>Helpers to read BlueZ property values.</summary>
public static class BlueZValues
{
    public static VariantValue Unwrap(VariantValue v)
    {
        while (v.Type == VariantValueType.Variant) v = v.GetVariantValue();
        return v;
    }

    public static bool TryGet(this Dictionary<string, VariantValue> props, string name, out VariantValue value)
    {
        if (props.TryGetValue(name, out var v)) { value = Unwrap(v); return true; }
        value = default;
        return false;
    }

    public static bool? Bool(this Dictionary<string, VariantValue> props, string name) =>
        props.TryGet(name, out var v) && v.Type == VariantValueType.Bool ? v.GetBool() : null;

    public static string? String(this Dictionary<string, VariantValue> props, string name) =>
        props.TryGet(name, out var v) && v.Type is VariantValueType.String or VariantValueType.ObjectPath
            ? (v.Type == VariantValueType.String ? v.GetString() : v.GetObjectPathAsString()) : null;

    /// <summary>ManufacturerData (a{qv}) → the payload for one company id.</summary>
    public static byte[]? ManufacturerData(this Dictionary<string, VariantValue> props, ushort companyId)
    {
        if (!props.TryGet("ManufacturerData", out var dict) || dict.Type != VariantValueType.Dictionary) return null;
        for (int i = 0; i < dict.Count; i++)
        {
            var entry = dict.GetDictionaryEntry(i);
            if (Unwrap(entry.Key).GetUInt16() != companyId) continue;
            var data = Unwrap(entry.Value);
            return data.Type == VariantValueType.Array ? data.GetArray<byte>() : null;
        }
        return null;
    }

    public static List<(ushort Company, byte[] Payload)> AllManufacturerData(this Dictionary<string, VariantValue> props)
    {
        var list = new List<(ushort, byte[])>();
        if (!props.TryGet("ManufacturerData", out var dict) || dict.Type != VariantValueType.Dictionary) return list;
        for (int i = 0; i < dict.Count; i++)
        {
            var entry = dict.GetDictionaryEntry(i);
            var data = Unwrap(entry.Value);
            if (data.Type == VariantValueType.Array) list.Add((Unwrap(entry.Key).GetUInt16(), data.GetArray<byte>()));
        }
        return list;
    }

    /// <summary>"/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF" → 0xAABBCCDDEEFF.</summary>
    public static ulong? AddressFromPath(string path)
    {
        int i = path.LastIndexOf("/dev_", StringComparison.Ordinal);
        if (i < 0) return null;
        var hex = path[(i + 5)..];
        int slash = hex.IndexOf('/');
        if (slash >= 0) hex = hex[..slash];
        hex = hex.Replace("_", "");
        return hex.Length == 12 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var a) ? a : null;
    }

    /// <summary>The device object a GATT object belongs to.</summary>
    public static string? DevicePath(string path)
    {
        int i = path.LastIndexOf("/dev_", StringComparison.Ordinal);
        if (i < 0) return null;
        int end = path.IndexOf('/', i + 5);
        return end < 0 ? path : path[..end];
    }

    public static string FormatAddress(ulong a) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => ((byte)(a >> (8 * (5 - i)))).ToString("X2")));
}
