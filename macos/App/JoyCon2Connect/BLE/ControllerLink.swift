import CoreBluetooth
import Foundation
import JoyCon2Kit

/// One connected controller: GATT discovery, the initialisation handshake, command
/// round-trips, input reports, rumble and the macOS keep-alive.
/// Everything runs on the Bluetooth queue it is created with.
final class ControllerLink: NSObject, CBPeripheralDelegate {
    let peripheral: CBPeripheral
    let queue: DispatchQueue
    private(set) var model: ControllerModel
    let advertisedPairingMode: Bool

    private(set) var info: DeviceInfo?
    private(set) var stick1Calibration: StickCalibration?
    private(set) var stick2Calibration: StickCalibration?
    private(set) var isReady = false

    /// Bonds the controller to this Mac (wake with any button). Set by the hub before `start()`.
    var bondHostLE: [UInt8]?
    var ledMask: UInt8 = 0x01

    var onReady: ((ControllerLink) -> Void)?
    var onReport: ((ControllerLink, InputReport) -> Void)?
    var onFailure: ((ControllerLink, String) -> Void)?
    var log: ((String) -> Void)?

    private var characteristics: [CBUUID: CBCharacteristic] = [:]
    private var handshakeStarted = false

    // Command round-trips are serialised: one in flight, matched by id + subcommand.
    private struct PendingCommand {
        let id: UInt8
        let sub: UInt8
        let completion: (CommandResponse?) -> Void
        let timeout: DispatchWorkItem
    }
    private var pending: PendingCommand?
    private var commandQueue: [(frame: Data, timeout: TimeInterval, completion: (CommandResponse?) -> Void)] = []

    // Rumble / keep-alive
    private var tick: DispatchSourceTimer?
    private var lastWrite = Date.distantPast
    private var rumbleLow = 0.0, rumbleHigh = 0.0
    private var rumbleUpdated = Date.distantPast
    private var rumbleSequence: UInt8 = 0
    private var rumbleWasActive = false
    var rumbleScale = 1.0

    // Statistics
    private var reportsThisWindow = 0
    private var windowStart = Date()
    private(set) var reportRate = 0.0
    private(set) var lastReportAt = Date.distantPast

    init(peripheral: CBPeripheral, model: ControllerModel, pairingMode: Bool, queue: DispatchQueue) {
        self.peripheral = peripheral
        self.model = model
        self.advertisedPairingMode = pairingMode
        self.queue = queue
        super.init()
    }

    var identifier: UUID { peripheral.identifier }
    var serial: String { info?.serialNumber ?? peripheral.identifier.uuidString }

    func start() {
        peripheral.delegate = self
        peripheral.discoverServices([CBUUID(string: Switch2GATT.hidService)])
    }

    func stop() {
        tick?.cancel()
        tick = nil
        pending?.timeout.cancel()
        pending = nil
        commandQueue.removeAll()
    }

    // MARK: - GATT discovery

    func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: Error?) {
        guard let service = peripheral.services?.first(where: { $0.uuid == CBUUID(string: Switch2GATT.hidService) }) else {
            onFailure?(self, "service HID Nintendo introuvable")
            return
        }
        peripheral.discoverCharacteristics(Switch2GATT.all.map { CBUUID(string: $0) }, for: service)
    }

    func peripheral(_ peripheral: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        for c in service.characteristics ?? [] { characteristics[c.uuid] = c }
        guard let response = characteristics[CBUUID(string: Switch2GATT.commandResponse)],
              characteristics[CBUUID(string: Switch2GATT.commandWrite)] != nil,
              characteristics[CBUUID(string: Switch2GATT.inputReport)] != nil else {
            onFailure?(self, "caractéristiques manquantes")
            return
        }
        // Replies must be subscribed before the first command.
        peripheral.setNotifyValue(true, for: response)
    }

    func peripheral(_ peripheral: CBPeripheral, didUpdateNotificationStateFor c: CBCharacteristic, error: Error?) {
        if let error {
            onFailure?(self, "abonnement refusé : \(error.localizedDescription)")
            return
        }
        if c.uuid == CBUUID(string: Switch2GATT.commandResponse), !handshakeStarted {
            handshakeStarted = true
            runHandshake()
        } else if c.uuid == CBUUID(string: Switch2GATT.inputReport), !isReady {
            isReady = true
            startTick()
            onReady?(self)
        }
    }

    func peripheral(_ peripheral: CBPeripheral, didUpdateValueFor c: CBCharacteristic, error: Error?) {
        guard let value = c.value else { return }
        if c.uuid == CBUUID(string: Switch2GATT.inputReport) {
            guard let report = InputReport(value) else { return }
            countReport()
            onReport?(self, report)
        } else if c.uuid == CBUUID(string: Switch2GATT.commandResponse) {
            handleResponse(value)
        }
    }

    // MARK: - Handshake (docs/PROTOCOL.md#séquence-dinitialisation)

    private func runHandshake() {
        readMemory(Switch2Memory.deviceInfo, length: 0x40) { [weak self] data in
            guard let self else { return }
            if let data, let info = DeviceInfo(bytes: data) {
                self.info = info
                if let m = info.model { self.model = m }
                self.log?("série \(info.serialNumber), accent #\(info.highlightColor.hex)")
            } else {
                self.log?("bloc d'information illisible")
            }
            self.readCalibrations {
                self.log?("calibration stick : \(self.stick1Calibration.map { "centre \($0.centerX),\($0.centerY)" } ?? "aucune (apprentissage)")")
                self.configure()
            }
        }
    }

    private func readCalibrations(_ done: @escaping () -> Void) {
        readStick(user: Switch2Memory.userStick1, factory: Switch2Memory.factoryStick1) { [weak self] cal in
            guard let self else { return }
            self.stick1Calibration = cal
            guard self.model == .proController || self.model == .gameCube else { done(); return }
            self.readStick(user: Switch2Memory.userStick2, factory: Switch2Memory.factoryStick2) { cal in
                self.stick2Calibration = cal
                done()
            }
        }
    }

    private func readStick(user: UInt32, factory: UInt32, _ done: @escaping (StickCalibration?) -> Void) {
        readMemory(user, length: 0x0B) { [weak self] data in
            if let data, let cal = StickCalibration(userBlock: data) { done(cal); return }
            self?.readMemory(factory, length: 0x09) { data in
                done(data.flatMap { StickCalibration(bytes: $0) })
            }
        }
    }

    private func configure() {
        let flags = model.featureFlags
        send(Switch2Command.playerLEDs(ledMask)) { [weak self] _ in
            guard let self else { return }
            self.send(Switch2Command.featureMask(flags)) { _ in
                self.send(Switch2Command.featureEnable(flags)) { _ in
                    self.bondIfNeeded {
                        self.send(Switch2Command.vibrationSample(0x03)) { _ in }
                        if let input = self.characteristics[CBUUID(string: Switch2GATT.inputReport)] {
                            self.peripheral.setNotifyValue(true, for: input)
                        }
                    }
                }
            }
        }
    }

    /// Stores this Mac in the controller so a button press wakes it toward us.
    private func bondIfNeeded(_ done: @escaping () -> Void) {
        guard advertisedPairingMode else { done(); return }
        guard let host = bondHostLE else { log?("adresse Bluetooth du Mac inconnue : pas de mémorisation"); done(); return }
        send(Switch2Command.pairSetAddress(hostLE: host)) { [weak self] r in
            guard let self, r != nil else { done(); return }
            self.send(Switch2Command.pairKey()) { _ in
                self.send(Switch2Command.pairChallenge()) { _ in
                    self.send(Switch2Command.pairFinish()) { r in
                        self.log?("appairé à ce Mac (\(r != nil ? "ok" : "sans réponse"))")
                        done()
                    }
                }
            }
        }
    }

    // MARK: - Commands

    /// Memory read with transport 0x01, retried with 0x00 (sources disagree on which one answers).
    private func readMemory(_ address: UInt32, length: UInt8, _ done: @escaping (Data?) -> Void) {
        func attempt(_ transport: UInt8, _ next: (() -> Void)?) {
            send(Switch2Command.memoryRead(address: address, length: length, transport: transport), timeout: 0.6) { r in
                if let read = r?.memoryRead, read.address == address {
                    if address == Switch2Memory.deviceInfo { self.log?("lecture mémoire OK (transport \(transport))") }
                    done(read.bytes)
                }
                else if let next { next() }
                else { done(nil) }
            }
        }
        attempt(Switch2Command.transportBLE) { attempt(Switch2Command.transportUSB, nil) }
    }

    func send(_ frame: Data, timeout: TimeInterval = 1.0, _ completion: @escaping (CommandResponse?) -> Void) {
        commandQueue.append((frame, timeout, completion))
        pumpCommands()
    }

    private func pumpCommands() {
        guard pending == nil, !commandQueue.isEmpty,
              let write = characteristics[CBUUID(string: Switch2GATT.commandWrite)] else { return }
        let (frame, timeout, completion) = commandQueue.removeFirst()
        let id = frame[frame.startIndex], sub = frame[frame.startIndex + 3]
        let work = DispatchWorkItem { [weak self] in
            guard let self, let p = self.pending, p.id == id, p.sub == sub else { return }
            self.pending = nil
            p.completion(nil)
            self.pumpCommands()
        }
        pending = PendingCommand(id: id, sub: sub, completion: completion, timeout: work)
        queue.asyncAfter(deadline: .now() + timeout, execute: work)
        peripheral.writeValue(frame, for: write, type: .withoutResponse)
        lastWrite = Date()
    }

    private func handleResponse(_ data: Data) {
        guard let response = CommandResponse(data), let p = pending,
              response.id == p.id, response.subcommand == p.sub else { return }
        p.timeout.cancel()
        pending = nil
        p.completion(response)
        pumpCommands()
    }

    /// Fire-and-forget command that does not occupy the round-trip slot.
    private func post(_ frame: Data) {
        guard let write = characteristics[CBUUID(string: Switch2GATT.commandWrite)] else { return }
        peripheral.writeValue(frame, for: write, type: .withoutResponse)
        lastWrite = Date()
    }

    // MARK: - Player feedback

    func setPlayerLED(_ mask: UInt8) {
        ledMask = mask
        if isReady { post(Switch2Command.playerLEDs(mask)) }
    }

    /// Vibrates and flashes the LEDs so the user can tell which controller is which.
    func identify() {
        post(Switch2Command.vibrationSample(0x05))
        post(Switch2Command.playerLEDs(0xF0 | ledMask))
        queue.asyncAfter(deadline: .now() + 1.5) { [weak self] in
            guard let self else { return }
            self.post(Switch2Command.playerLEDs(self.ledMask))
        }
    }

    // MARK: - Rumble + keep-alive

    func setRumble(low: Double, high: Double) {
        rumbleLow = low * rumbleScale
        rumbleHigh = high * rumbleScale
        rumbleUpdated = Date()
    }

    private func startTick() {
        let t = DispatchSource.makeTimerSource(flags: .strict, queue: queue)
        t.schedule(deadline: .now() + .milliseconds(15), repeating: .milliseconds(15), leeway: .milliseconds(2))
        t.setEventHandler { [weak self] in self?.onTick() }
        t.resume()
        tick = t
    }

    private func onTick() {
        let now = Date()
        // A rumble request left unrefreshed for 3 s is dropped: a crashed game must not leave motors on.
        if now.timeIntervalSince(rumbleUpdated) > 3 { rumbleLow = 0; rumbleHigh = 0 }
        let active = rumbleLow > 0.01 || rumbleHigh > 0.01
        if active || rumbleWasActive {
            writeRumble(low: active ? rumbleLow : 0, high: active ? rumbleHigh : 0)
            rumbleWasActive = active
            return
        }
        // macOS drops the link ~15 s after the host's last write; refresh once a second.
        if now.timeIntervalSince(lastWrite) >= 1.0, pending == nil {
            post(Switch2Command.playerLEDs(ledMask))
        }
    }

    private func writeRumble(low: Double, high: Double) {
        guard let c = characteristics[CBUUID(string: model.vibrationCharacteristic)],
              peripheral.canSendWriteWithoutResponse else { return }
        let packet = HDRumble.packet(sequence: rumbleSequence, low: low, high: high, model: model)
        rumbleSequence &+= 1
        peripheral.writeValue(packet, for: c, type: .withoutResponse)
        lastWrite = Date()
    }

    private func countReport() {
        let now = Date()
        lastReportAt = now
        reportsThisWindow += 1
        let elapsed = now.timeIntervalSince(windowStart)
        if elapsed >= 1 {
            reportRate = Double(reportsThisWindow) / elapsed
            reportsThisWindow = 0
            windowStart = now
        }
    }
}
