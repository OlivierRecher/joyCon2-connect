using System.Net;
using System.Net.Sockets;
using JoyCon2.Core;

namespace JoyCon2Connect.Linux.Output;

/// <summary>cemuhook/DSU server on 127.0.0.1:26760 (motion for emulators). Same behaviour as the
/// Windows app; packets come from JoyCon2.Core.Dsu.</summary>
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
            Error = null;
            _cts = new CancellationTokenSource();
            _ = ReceiveLoop(_udp, _cts.Token);
        }
        catch (Exception e)
        {
            Error = e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
                ? $"port {port} déjà utilisé (une autre instance ou un autre serveur DSU ?)"
                : e.Message;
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
