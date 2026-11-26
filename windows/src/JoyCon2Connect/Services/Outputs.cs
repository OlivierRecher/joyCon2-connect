using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using JoyCon2.Core;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace JoyCon2Connect.Services;

/// <summary>Virtual Xbox 360 (XInput) controller through ViGEmBus: every PC game understands it.</summary>
public sealed class VirtualPad : IDisposable
{
    private static ViGEmClient? _client;
    private static readonly object ClientGate = new();

    public enum BusState { Unknown, Ready, Missing, Error }
    public static BusState State { get; private set; }
    public static string? Error { get; private set; }

    /// <summary>Connects to ViGEmBus once; reports Missing when the driver is not installed.</summary>
    public static bool EnsureBus()
    {
        lock (ClientGate)
        {
            if (_client is not null) return true;
            try
            {
                _client = new ViGEmClient();
                State = BusState.Ready;
                Error = null;
                return true;
            }
            catch (VigemBusNotFoundException)
            {
                State = BusState.Missing;
                Error = "ViGEmBus n'est pas installé";
            }
            catch (Exception e)
            {
                State = BusState.Error;
                Error = e.Message;
            }
            return false;
        }
    }

    private readonly IXbox360Controller _pad;

    /// <summary>XInput slot Windows gave this pad (0-3), once known.</summary>
    public int? UserIndex { get; private set; }

    public static VirtualPad? TryCreate(Action<double, double> onRumble, Action<int> onUserIndex)
    {
        if (!EnsureBus()) return null;
        try { return new VirtualPad(onRumble, onUserIndex); }
        catch (Exception e) { State = BusState.Error; Error = e.Message; return null; }
    }

    private VirtualPad(Action<double, double> onRumble, Action<int> onUserIndex)
    {
        _pad = _client!.CreateXbox360Controller();
        _pad.AutoSubmitReport = false;
        _pad.FeedbackReceived += (_, e) =>
        {
            onRumble(e.LargeMotor / 255.0, e.SmallMotor / 255.0);
            if (UserIndex != e.LedNumber && e.LedNumber < 4)
            {
                UserIndex = e.LedNumber;
                onUserIndex(e.LedNumber);
            }
        };
        _pad.Connect();
    }

    public void Send(GamepadState s)
    {
        var r = XInputReport.From(s);
        _pad.SetButtonsFull(r.Buttons);
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, r.LeftTrigger);
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, r.RightTrigger);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, r.ThumbLX);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, r.ThumbLY);
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, r.ThumbRX);
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, r.ThumbRY);
        try { _pad.SubmitReport(); } catch (VigemTargetNotPluggedInException) { }
    }

    public void Dispose()
    {
        try { _pad.Disconnect(); } catch { }
    }
}

/// <summary>cemuhook/DSU server on 127.0.0.1:26760 (motion for emulators).</summary>
public sealed class DsuServer : IDisposable
{
    private sealed class Client
    {
        public HashSet<byte> Slots { get; } = [];
        public bool AllSlots { get; set; }
        public long LastRequest { get; set; } = Environment.TickCount64;
    }

    private readonly object _gate = new();
    private readonly Dictionary<IPEndPoint, Client> _clients = [];
    private readonly Dictionary<byte, Dsu.SlotInfo> _slots = [];
    private readonly Dictionary<byte, uint> _packetNumbers = [];
    private readonly uint _serverId = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;

    public bool IsRunning => _udp is not null;
    public string? Error { get; private set; }

    public void Start(int port = Dsu.DefaultPort)
    {
        if (_udp is not null) return;
        try
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
            // Don't let an ICMP "port unreachable" from a closed client kill the socket.
            const int SIO_UDP_CONNRESET = -1744830452;
            _udp.Client.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null);
            Error = null;
            _cts = new CancellationTokenSource();
            _ = ReceiveLoop(_udp, _cts.Token);
        }
        catch (Exception e)
        {
            Error = e.Message;
            _udp = null;
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _udp?.Dispose();
        _udp = null;
        lock (_gate) _clients.Clear();
    }

    private async Task ReceiveLoop(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(ct); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            var request = Dsu.ParseRequest(r.Buffer);
            if (request is null) continue;
            Client client;
            lock (_gate)
            {
                if (!_clients.TryGetValue(r.RemoteEndPoint, out client!)) _clients[r.RemoteEndPoint] = client = new Client();
                client.LastRequest = Environment.TickCount64;
            }
            switch (request)
            {
                case Dsu.VersionRequest:
                    await SafeSend(udp, Dsu.VersionResponse(_serverId), r.RemoteEndPoint);
                    break;
                case Dsu.PortInfoRequest p:
                    foreach (var slot in p.Slots)
                    {
                        Dsu.SlotInfo info;
                        lock (_gate) info = _slots.GetValueOrDefault(slot) ?? new Dsu.SlotInfo(slot, false);
                        await SafeSend(udp, Dsu.PortInfoResponse(_serverId, info), r.RemoteEndPoint);
                    }
                    break;
                case Dsu.PadDataRequest pad:
                    lock (_gate)
                    {
                        if (pad.Slot is { } s) client.Slots.Add(s); else client.AllSlots = true;
                    }
                    break;
            }
        }
    }

    private static async Task SafeSend(UdpClient udp, byte[] data, IPEndPoint to)
    {
        try { await udp.SendAsync(data, to); } catch { }
    }

    public void Update(byte slot, Dsu.SlotInfo info, GamepadState state, MotionSample motion)
    {
        var udp = _udp;
        List<IPEndPoint> targets;
        byte[] packet;
        lock (_gate)
        {
            _slots[slot] = info;
            if (udp is null || _clients.Count == 0) return;
            uint n = _packetNumbers[slot] = _packetNumbers.GetValueOrDefault(slot) + 1;
            packet = Dsu.PadDataResponse(_serverId, info, n, state, motion);
            long now = Environment.TickCount64;
            foreach (var stale in _clients.Where(c => now - c.Value.LastRequest > 6000).Select(c => c.Key).ToList())
                _clients.Remove(stale);
            targets = _clients.Where(c => c.Value.AllSlots || c.Value.Slots.Contains(slot)).Select(c => c.Key).ToList();
        }
        foreach (var t in targets)
        {
            try { udp.Send(packet, packet.Length, t); } catch { }
        }
    }

    public void Clear(byte slot)
    {
        lock (_gate) _slots.Remove(slot);
    }

    public void Dispose() => Stop();
}

/// <summary>Pointer control from the Joy-Con 2 optical sensor via SendInput.</summary>
public sealed class MouseDriver
{
    public double Sensitivity { get; set; } = 0.35;
    private bool _left, _right;
    private double _remX, _remY;

    public void Move(int dx, int dy)
    {
        double fx = dx * Sensitivity + _remX, fy = dy * Sensitivity + _remY;
        int ix = (int)Math.Truncate(fx), iy = (int)Math.Truncate(fy);
        _remX = fx - ix; _remY = fy - iy;
        if (ix != 0 || iy != 0) Send(new MOUSEINPUT { dx = ix, dy = iy, dwFlags = MOUSEEVENTF_MOVE });
    }

    public void SetButtons(bool left, bool right)
    {
        if (left != _left) { _left = left; Send(new MOUSEINPUT { dwFlags = left ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP }); }
        if (right != _right) { _right = right; Send(new MOUSEINPUT { dwFlags = right ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP }); }
    }

    public void Scroll(double x, double y)
    {
        int sy = (int)Math.Round(y * 40), sx = (int)Math.Round(x * 40);
        if (sy != 0) Send(new MOUSEINPUT { mouseData = unchecked((uint)sy), dwFlags = MOUSEEVENTF_WHEEL });
        if (sx != 0) Send(new MOUSEINPUT { mouseData = unchecked((uint)sx), dwFlags = MOUSEEVENTF_HWHEEL });
    }

    public void ReleaseAll() => SetButtons(false, false);

    private static void Send(MOUSEINPUT mi)
    {
        var input = new INPUT { type = 0, U = new InputUnion { mi = mi } };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    private const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion U; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
