import Foundation
import JoyCon2Kit
import Network

/// cemuhook/DSU server on 127.0.0.1:26760: buttons, sticks and motion for emulators.
/// Works without any special entitlement.
final class DSUServer: @unchecked Sendable {
    private let queue = DispatchQueue(label: "joycon2connect.dsu", qos: .userInteractive)
    private var listener: NWListener?
    private let serverID = UInt32.random(in: 1...UInt32.max)

    private final class Client {
        let connection: NWConnection
        var slots: Set<UInt8> = []
        var allSlots = false
        var lastRequest = Date()
        init(_ c: NWConnection) { connection = c }
    }
    private var clients: [ObjectIdentifier: Client] = [:]
    private var slotInfo: [UInt8: DSU.SlotInfo] = [:]
    private var packetNumbers: [UInt8: UInt32] = [:]

    private(set) var isRunning = false
    var onStatus: ((Bool, String?) -> Void)?

    func start(port: UInt16 = DSU.defaultPort) {
        queue.async { [self] in
            guard listener == nil else { return }
            let params = NWParameters.udp
            params.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: NWEndpoint.Port(rawValue: port)!)
            params.allowLocalEndpointReuse = true
            do {
                let l = try NWListener(using: params)
                l.newConnectionHandler = { [weak self] c in self?.accept(c) }
                l.stateUpdateHandler = { [weak self] state in
                    guard let self else { return }
                    switch state {
                    case .ready: self.isRunning = true; self.onStatus?(true, nil)
                    case .failed(let e): self.isRunning = false; self.onStatus?(false, e.localizedDescription); self.stopNow()
                    default: break
                    }
                }
                l.start(queue: queue)
                listener = l
            } catch {
                onStatus?(false, error.localizedDescription)
            }
        }
    }

    func stop() { queue.async { [self] in stopNow(); onStatus?(false, nil) } }

    private func stopNow() {
        listener?.cancel()
        listener = nil
        clients.values.forEach { $0.connection.cancel() }
        clients.removeAll()
        isRunning = false
    }

    private func accept(_ c: NWConnection) {
        let client = Client(c)
        clients[ObjectIdentifier(c)] = client
        c.start(queue: queue)
        receive(client)
    }

    private func receive(_ client: Client) {
        client.connection.receiveMessage { [weak self] data, _, _, error in
            guard let self else { return }
            if let data { self.handle(data, from: client) }
            if error == nil { self.receive(client) } else { self.clients[ObjectIdentifier(client.connection)] = nil }
        }
    }

    private func handle(_ data: Data, from client: Client) {
        guard let request = DSU.parseRequest(data) else { return }
        client.lastRequest = Date()
        switch request {
        case .version:
            client.connection.send(content: DSU.versionResponse(serverID: serverID), completion: .idempotent)
        case .portInfo(let slots):
            for s in slots {
                let info = slotInfo[s] ?? DSU.SlotInfo(slot: s, connected: false)
                client.connection.send(content: DSU.portInfoResponse(serverID: serverID, info: info), completion: .idempotent)
            }
        case .padData(let slot):
            if let slot { client.slots.insert(slot) } else { client.allSlots = true }
        }
    }

    /// Publishes a slot's state to subscribed clients. Called from the Bluetooth queue.
    func update(slot: UInt8, info: DSU.SlotInfo, state: GamepadState, motion: MotionSample) {
        queue.async { [self] in
            slotInfo[slot] = info
            guard !clients.isEmpty else { return }
            let n = (packetNumbers[slot] ?? 0) &+ 1
            packetNumbers[slot] = n
            let packet = DSU.padDataResponse(serverID: serverID, info: info, packetNumber: n, state: state, motion: motion)
            let now = Date()
            for (key, client) in clients {
                // Clients re-register every second or so; forget silent ones.
                if now.timeIntervalSince(client.lastRequest) > 6 {
                    client.connection.cancel()
                    clients[key] = nil
                    continue
                }
                if client.allSlots || client.slots.contains(slot) {
                    client.connection.send(content: packet, completion: .idempotent)
                }
            }
        }
    }

    func clear(slot: UInt8) {
        queue.async { [self] in slotInfo[slot] = nil }
    }
}
