import Foundation
import JoyCon2Kit

/// A physical controller attached to a player. Survives short disconnections so the
/// virtual pad a game holds on to does not vanish.
final class Member: @unchecked Sendable {
    let id: UUID
    let model: ControllerModel
    var serial: String
    var link: ControllerLink?
    var info: DeviceInfo?
    var lostAt: Date?
    var stick1: AdaptiveStickCalibrator
    var stick2: AdaptiveStickCalibrator
    var gyroBias = GyroBiasCalibrator()
    var mouse = OpticalMouseTracker()
    var mouseMode = false
    var input = CalibratedInput()
    var batteryMillivolts = 0
    var charging = false

    init(link: ControllerLink) {
        id = link.identifier
        model = link.model
        serial = link.serial
        info = link.info
        self.link = link
        stick1 = AdaptiveStickCalibrator(factory: link.stick1Calibration)
        stick2 = AdaptiveStickCalibrator(factory: link.stick2Calibration)
    }

    var side: ControllerModel? { model.isJoyCon ? model : nil }
}

final class Player: @unchecked Sendable {
    var index: Int
    var members: [Member] = []
    var pad: VirtualGamepad?
    var state = GamepadState()

    init(index: Int) { self.index = index }

    var layout: PadLayout {
        let left = members.contains { $0.model == .joyConLeft }
        let right = members.contains { $0.model == .joyConRight }
        if left && right { return .dual }
        if left { return .singleLeft }
        if right { return .singleRight }
        return .full
    }

    func member(_ model: ControllerModel) -> Member? { members.first { $0.model == model } }

    /// The IMU used for DSU: the right Joy-Con of a pair, else the only controller.
    var motionSource: Member? {
        layout == .dual ? (member(.joyConRight)?.link != nil ? member(.joyConRight) : member(.joyConLeft)) : members.first
    }
}

// MARK: - Snapshots for the UI (value types, published on the main queue)

struct MemberSnapshot: Identifiable, Equatable {
    let id: UUID
    let model: ControllerModel
    let accentHex: String?
    let battery: Int
    let charging: Bool
    let reportRate: Double
    let connected: Bool
    let mouseMode: Bool
    let calibrated: Bool
}

struct PlayerSnapshot: Identifiable, Equatable {
    let id: Int
    let layout: PadLayout
    let members: [MemberSnapshot]
    let state: GamepadState
    let hasVirtualPad: Bool
}

/// Owns players and routes every input report to the outputs. Confined to the Bluetooth queue.
final class ControllerHub: @unchecked Sendable {
    let queue: DispatchQueue
    let bluetooth: BluetoothManager
    let dsu: DSUServer
    private let mouse = MouseDriver()
    private(set) var players: [Player] = []
    private var membersByLink: [UUID: (Player, Member)] = [:]
    private var lastPublish = Date.distantPast
    private var publishPending = false
    private static let maxPlayers = 8
    private static let returnWindow: TimeInterval = 120

    var settings = AppSettings() {
        didSet { applySettings(old: oldValue) }
    }
    var publish: (([PlayerSnapshot]) -> Void)?
    var log: ((String) -> Void)?

    init(bluetooth: BluetoothManager, dsu: DSUServer) {
        self.bluetooth = bluetooth
        self.dsu = dsu
        self.queue = bluetooth.queue
        bluetooth.shouldConnect = { [weak self] adv, id in self?.shouldConnect(adv, id) ?? false }
        bluetooth.prepareLink = { [weak self] link in self?.prepare(link) }
        bluetooth.onLinkLost = { [weak self] link, reason in self?.lost(link, reason) }
    }

    // MARK: Connection policy

    private func shouldConnect(_ adv: Switch2Advertisement, _ id: UUID) -> Bool {
        if adv.isPairingMode { return true }               // SYNC held: explicit intent
        if adv.isBonded(to: bluetooth.hostAddressBE) { return true } // button press on a controller bonded to us
        // A controller we already know this session (e.g. bonding disabled) waking up.
        return players.contains { $0.members.contains { $0.id == id && $0.link == nil } } && !adv.isWakeConsole
    }

    private func prepare(_ link: ControllerLink) {
        link.ledMask = Switch2Command.ledMask(player: nextFreeIndex())
        link.rumbleScale = 1   // strength is applied once, in ensurePad's rumble callback
        if !settings.rememberControllers { link.bondHostLE = nil }
        link.log = { [weak self] msg in self?.log?("\(link.model.displayName) : \(msg)") }
        link.onReady = { [weak self] link in self?.ready(link) }
        link.onReport = { [weak self] link, report in self?.handle(report, from: link) }
    }

    private func ready(_ link: ControllerLink) {
        // Returning controller: reattach to its previous player.
        for player in players {
            if let m = player.members.first(where: { ($0.id == link.identifier || $0.serial == link.serial) && $0.link == nil }) {
                m.link = link
                m.lostAt = nil
                membersByLink[link.identifier] = (player, m)
                link.setPlayerLED(Switch2Command.ledMask(player: player.index))
                log?("\(link.model.displayName) reconnectée (joueur \(player.index + 1))")
                schedulePublish()
                return
            }
        }
        let member = Member(link: link)
        let player: Player
        if settings.autoPairJoyCons, let partner = joyConPartner(for: link.model) {
            player = partner
        } else {
            player = Player(index: nextFreeIndex())
            players.append(player)
            players.sort { $0.index < $1.index }
        }
        player.members.append(member)
        membersByLink[link.identifier] = (player, member)
        ensurePad(player)
        refreshLEDs(player)
        log?("\(link.model.displayName) prête — joueur \(player.index + 1)")
        logRate(of: link, after: 3)
        schedulePublish()
    }

    /// Logs the measured report rate every few seconds while the controller stays connected.
    private func logRate(of link: ControllerLink, after delay: TimeInterval) {
        queue.asyncAfter(deadline: .now() + delay) { [weak self, weak link] in
            guard let self, let link, link.isReady, self.membersByLink[link.identifier] != nil else { return }
            self.log?("\(link.model.displayName) : \(Int(link.reportRate.rounded())) rapports/s")
            self.logRate(of: link, after: 60)
        }
    }

    private func joyConPartner(for model: ControllerModel) -> Player? {
        guard model.isJoyCon else { return nil }
        let opposite: ControllerModel = model == .joyConLeft ? .joyConRight : .joyConLeft
        return players.first { $0.members.count == 1 && $0.members[0].model == opposite }
    }

    private func nextFreeIndex() -> Int {
        let used = Set(players.map(\.index))
        return (0..<Self.maxPlayers).first { !used.contains($0) } ?? players.count
    }

    private func lost(_ link: ControllerLink, _ reason: String) {
        guard let (player, member) = membersByLink.removeValue(forKey: link.identifier) else { return }
        member.link = nil
        member.lostAt = Date()
        member.input = CalibratedInput()
        if member.mouseMode { mouse.releaseAll() }
        log?("\(member.model.displayName) perdue (\(reason))")
        pushState(player)
        schedulePublish()
        queue.asyncAfter(deadline: .now() + Self.returnWindow) { [weak self] in self?.expire(member, from: player) }
    }

    private func expire(_ member: Member, from player: Player) {
        guard member.link == nil, let lostAt = member.lostAt,
              Date().timeIntervalSince(lostAt) >= Self.returnWindow - 1 else { return }
        player.members.removeAll { $0 === member }
        if player.members.isEmpty {
            player.pad = nil
            if player.index < DSU.slotCount { dsu.clear(slot: UInt8(player.index)) }
            players.removeAll { $0 === player }
        }
        schedulePublish()
    }

    // MARK: Input path (hot)

    private func handle(_ report: InputReport, from link: ControllerLink) {
        guard let (player, member) = membersByLink[link.identifier] else { return }
        member.batteryMillivolts = Int(report.batteryMillivolts)
        member.charging = BatteryGauge.isCharging(chargeState: report.chargeState, current: report.batteryCurrent)

        var input = CalibratedInput(buttons: report.buttons)
        if member.model.isJoyCon {
            let raw = report.mainStickRaw(for: member.model)
            let n = member.stick1.process(x: raw.x, y: raw.y)
            input.leftStick = StickValue(x: n.x, y: n.y)
        } else {
            let l = member.stick1.process(x: report.leftStickRaw.x, y: report.leftStickRaw.y)
            let r = member.stick2.process(x: report.rightStickRaw.x, y: report.rightStickRaw.y)
            input.leftStick = StickValue(x: l.x, y: l.y)
            input.rightStick = StickValue(x: r.x, y: r.y)
            if member.model == .gameCube {
                input.leftTrigger = Self.gameCubeTrigger(report.leftTriggerRaw)
                input.rightTrigger = Self.gameCubeTrigger(report.rightTriggerRaw)
            }
        }

        if member.mouseMode {
            driveMouse(member, report: report, input: input)
            member.input = CalibratedInput()
        } else {
            member.input = input
        }
        pushState(player)

        if member === player.motionSource, settings.dsuServer, player.index < DSU.slotCount {
            let g = member.gyroBias.process((report.gyro.x, report.gyro.y, report.gyro.z))
            let motion = MotionConverter.convert(accel: (report.accel.x, report.accel.y, report.accel.z), gyro: g,
                                                 timestampMicros: DispatchTime.now().uptimeNanoseconds / 1000)
            let u = link.identifier.uuid
            let info = DSU.SlotInfo(slot: UInt8(player.index), connected: true, hasGyro: true,
                                    mac: [u.0, u.1, u.2, u.3, u.4, u.5],
                                    battery: DSU.SlotInfo.batteryByte(percent: BatteryGauge.percent(millivolts: member.batteryMillivolts),
                                                                      charging: member.charging))
            dsu.update(slot: UInt8(player.index), info: info, state: player.state, motion: motion)
        }
        schedulePublish()
    }

    private func pushState(_ player: Player) {
        var s: GamepadState
        switch player.layout {
        case .full:
            let m = player.members.first
            s = ControllerMapper.full(m?.input ?? CalibratedInput(), analogTriggers: m?.model == .gameCube)
        case .dual:
            s = ControllerMapper.dual(left: player.member(.joyConLeft)?.input, right: player.member(.joyConRight)?.input)
        case .singleLeft:
            s = ControllerMapper.singleLeft(player.members[0].input)
        case .singleRight:
            s = ControllerMapper.singleRight(player.members[0].input)
        }
        let shaper = StickShaper(deadZone: settings.deadZone)
        let l = shaper.shape(x: s.leftStick.x, y: s.leftStick.y)
        let r = shaper.shape(x: s.rightStick.x, y: s.rightStick.y)
        s.leftStick = StickValue(x: l.x, y: l.y)
        s.rightStick = StickValue(x: r.x, y: r.y)
        if settings.nintendoLayout { s.buttons = Self.swapToLabels(s.buttons) }
        player.state = s
        player.pad?.send(s)
    }

    /// GameCube triggers rest near 32 and reach their first stop around 190.
    static func gameCubeTrigger(_ raw: UInt8) -> Double {
        min(1, max(0, (Double(raw) - 37) / (190 - 37)))
    }

    static func swapToLabels(_ b: PadButtons) -> PadButtons {
        var o = b.subtracting([.south, .east, .west, .north])
        if b.contains(.south) { o.insert(.east) }
        if b.contains(.east) { o.insert(.south) }
        if b.contains(.west) { o.insert(.north) }
        if b.contains(.north) { o.insert(.west) }
        return o
    }

    private func driveMouse(_ member: Member, report: InputReport, input: CalibratedInput) {
        mouse.sensitivity = settings.mouseSensitivity
        if let d = member.mouse.delta(x: report.mouseX, y: report.mouseY, distance: report.mouseDistance) {
            mouse.move(dx: d.dx, dy: d.dy)
        }
        let b = report.buttons
        let isRight = member.model == .joyConRight
        mouse.setButtons(left: b.contains(isRight ? .r : .l), right: b.contains(isRight ? .zr : .zl))
        let scroll = StickShaper(deadZone: 0.2).shape(x: input.leftStick.x, y: input.leftStick.y)
        mouse.scroll(x: scroll.x, y: scroll.y)
    }

    // MARK: Outputs

    private func ensurePad(_ player: Player) {
        guard settings.virtualGamepad, player.pad == nil else { return }
        player.pad = VirtualGamepad(player: player.index) { [weak self, weak player] strong, weak in
            self?.queue.async {
                guard let self, let player else { return }
                let s = strong * self.settings.rumbleStrength, w = weak * self.settings.rumbleStrength
                for m in player.members { m.link?.setRumble(low: s, high: w) }
            }
        }
    }

    private func refreshLEDs(_ player: Player) {
        for m in player.members { m.link?.setPlayerLED(Switch2Command.ledMask(player: player.index)) }
    }

    private func applySettings(old: AppSettings) {
        if settings.virtualGamepad != old.virtualGamepad {
            for p in players {
                if settings.virtualGamepad { ensurePad(p) } else { p.pad = nil }
            }
        }
        if settings.dsuServer != old.dsuServer {
            settings.dsuServer ? dsu.start() : dsu.stop()
        }
        schedulePublish()
    }

    // MARK: Actions from the UI

    func identify(player index: Int) {
        players.first { $0.index == index }?.members.forEach { $0.link?.identify() }
    }

    /// Explicit disconnection: the controller leaves its player at once (no return window).
    func disconnect(member id: UUID) {
        guard let player = players.first(where: { $0.members.contains { $0.id == id } }),
              let member = player.members.first(where: { $0.id == id }) else { return }
        player.members.removeAll { $0 === member }
        if member.mouseMode { mouse.releaseAll() }
        if let link = member.link {
            membersByLink[link.identifier] = nil
            bluetooth.disconnect(link)
        }
        if player.members.isEmpty {
            player.pad = nil
            if player.index < DSU.slotCount { dsu.clear(slot: UInt8(player.index)) }
            players.removeAll { $0 === player }
        } else {
            pushState(player)
        }
        schedulePublish()
    }

    /// Splits a Joy-Con pair into two sideways controllers.
    func split(player index: Int) {
        guard let p = players.first(where: { $0.index == index }), p.layout == .dual,
              let left = p.member(.joyConLeft) else { return }
        p.members.removeAll { $0 === left }
        let q = Player(index: nextFreeIndex())
        q.members = [left]
        players.append(q)
        players.sort { $0.index < $1.index }
        if let link = left.link { membersByLink[link.identifier] = (q, left) }
        ensurePad(q)
        refreshLEDs(p); refreshLEDs(q)
        pushState(p); pushState(q)
        schedulePublish()
    }

    /// Merges two single Joy-Cons (opposite sides) into one controller.
    func merge(_ a: Int, _ b: Int) {
        guard let pa = players.first(where: { $0.index == a }), let pb = players.first(where: { $0.index == b }),
              pa.members.count == 1, pb.members.count == 1,
              pa.members[0].model.isJoyCon, pb.members[0].model.isJoyCon,
              pa.members[0].model != pb.members[0].model else { return }
        let moved = pb.members[0]
        pa.members.append(moved)
        if let link = moved.link { membersByLink[link.identifier] = (pa, moved) }
        pb.pad = nil
        if pb.index < DSU.slotCount { dsu.clear(slot: UInt8(pb.index)) }
        players.removeAll { $0 === pb }
        refreshLEDs(pa)
        pushState(pa)
        schedulePublish()
    }

    func toggleMouse(member id: UUID) {
        for p in players {
            guard let m = p.members.first(where: { $0.id == id }), m.model.isJoyCon else { continue }
            m.mouseMode.toggle()
            m.mouse.reset()
            if !m.mouseMode { mouse.releaseAll() }
            if m.mouseMode, !MouseDriver.isTrusted { DispatchQueue.main.async { MouseDriver.requestPermission() } }
        }
        schedulePublish()
    }

    // MARK: Publishing (throttled to ~25 Hz; the UI never slows the input path)

    private func schedulePublish() {
        guard !publishPending else { return }
        let wait = max(0, 0.04 - Date().timeIntervalSince(lastPublish))
        publishPending = true
        queue.asyncAfter(deadline: .now() + wait) { [weak self] in
            guard let self else { return }
            self.publishPending = false
            self.lastPublish = Date()
            let snapshot = self.players.map { p in
                PlayerSnapshot(id: p.index, layout: p.layout, members: p.members.map { m in
                    MemberSnapshot(id: m.id, model: m.model, accentHex: (m.link?.info ?? m.info)?.highlightColor.hex,
                                   battery: BatteryGauge.percent(millivolts: m.batteryMillivolts), charging: m.charging,
                                   reportRate: m.link?.reportRate ?? 0, connected: m.link != nil,
                                   mouseMode: m.mouseMode, calibrated: m.stick1.isFactory)
                }, state: p.state, hasVirtualPad: p.pad != nil)
            }
            self.publish?(snapshot)
        }
    }
}
