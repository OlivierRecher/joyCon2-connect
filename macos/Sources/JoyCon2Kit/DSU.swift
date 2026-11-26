import Foundation

/// cemuhook / DSU protocol (https://v1993.github.io/cemuhook-protocol/), the de-facto way to
/// feed motion to emulators (Dolphin, Cemu, Ryujinx/Eden, Citra, PCSX2…).
public enum DSU {
    public static let defaultPort: UInt16 = 26760
    public static let protocolVersion: UInt16 = 1001
    public static let slotCount = 4

    public enum MessageType: UInt32 {
        case version = 0x100000
        case portInfo = 0x100001
        case padData = 0x100002
    }

    public struct SlotInfo: Equatable, Sendable {
        public var slot: UInt8
        public var connected: Bool
        public var hasGyro: Bool
        public var mac: [UInt8]   // 6 bytes
        public var battery: UInt8 // 0 n/a, 1 dying … 5 full, 0xEE charging, 0xEF charged

        public init(slot: UInt8, connected: Bool, hasGyro: Bool = true, mac: [UInt8] = [0, 0, 0, 0, 0, 0], battery: UInt8 = 0) {
            self.slot = slot; self.connected = connected; self.hasGyro = hasGyro
            self.mac = mac; self.battery = battery
        }

        public static func batteryByte(percent: Int, charging: Bool) -> UInt8 {
            if charging { return percent >= 100 ? 0xEF : 0xEE }
            switch percent {
            case 90...: return 0x05
            case 70..<90: return 0x04
            case 40..<70: return 0x03
            case 15..<40: return 0x02
            default: return 0x01
            }
        }
    }

    // MARK: Requests

    public enum Request: Equatable, Sendable {
        case version
        case portInfo(slots: [UInt8])
        /// `slot` nil = every slot (mac-based or "all" registration).
        case padData(slot: UInt8?)
    }

    /// Validates magic, version and CRC, then decodes a client datagram.
    public static func parseRequest(_ d: Data) -> Request? {
        guard d.count >= 20, d.prefix(4) == Data("DSUC".utf8) else { return nil }
        let length = Int(d.u16(6))
        guard d.count >= 16 + length else { return nil }
        var zeroed = Data(d.prefix(16 + length))
        let crc = zeroed.u32(8)
        zeroed.replaceSubrange((zeroed.startIndex + 8)..<(zeroed.startIndex + 12), with: [0, 0, 0, 0])
        guard CRC32.checksum(zeroed) == crc else { return nil }
        switch d.u32(16) {
        case MessageType.version.rawValue:
            return .version
        case MessageType.portInfo.rawValue:
            let count = max(0, min(4, Int(Int32(bitPattern: d.u32(20)))))
            let slots = (0..<count).map { d.u8(24 + $0) }.filter { $0 < 4 }
            return .portInfo(slots: slots)
        case MessageType.padData.rawValue:
            let flags = d.u8(20)
            if flags & 0x01 != 0 { return .padData(slot: d.u8(21)) }
            return .padData(slot: nil)
        default:
            return nil
        }
    }

    // MARK: Responses

    public static func versionResponse(serverID: UInt32) -> Data {
        var p = header(serverID: serverID, type: .version)
        p.appendLE(protocolVersion)
        return seal(p)
    }

    public static func portInfoResponse(serverID: UInt32, info: SlotInfo) -> Data {
        var p = header(serverID: serverID, type: .portInfo)
        appendSlot(&p, info)
        p.append(0)
        return seal(p)
    }

    public static func padDataResponse(serverID: UInt32, info: SlotInfo, packetNumber: UInt32,
                                       state: GamepadState, motion: MotionSample) -> Data {
        var p = header(serverID: serverID, type: .padData)
        p.reserveCapacity(100)
        appendSlot(&p, info)
        p.append(info.connected ? 1 : 0)
        p.appendLE(packetNumber)
        let b = state.buttons
        var b1: UInt8 = 0
        if b.contains(.left) { b1 |= 0x80 }
        if b.contains(.down) { b1 |= 0x40 }
        if b.contains(.right) { b1 |= 0x20 }
        if b.contains(.up) { b1 |= 0x10 }
        if b.contains(.start) { b1 |= 0x08 }
        if b.contains(.rs) { b1 |= 0x04 }
        if b.contains(.ls) { b1 |= 0x02 }
        if b.contains(.back) { b1 |= 0x01 }
        var b2: UInt8 = 0
        if b.contains(.west) { b2 |= 0x80 }
        if b.contains(.south) { b2 |= 0x40 }
        if b.contains(.east) { b2 |= 0x20 }
        if b.contains(.north) { b2 |= 0x10 }
        if b.contains(.rb) { b2 |= 0x08 }
        if b.contains(.lb) { b2 |= 0x04 }
        if state.rightTrigger > 0.5 { b2 |= 0x02 }
        if state.leftTrigger > 0.5 { b2 |= 0x01 }
        p.append(b1)
        p.append(b2)
        p.append(b.contains(.guide) ? 1 : 0)
        p.append(b.contains(.share) ? 1 : 0)   // touchpad click
        p.append(stickByte(state.leftStick.x))
        p.append(stickByte(state.leftStick.y))
        p.append(stickByte(state.rightStick.x))
        p.append(stickByte(state.rightStick.y))
        let analog: [PadButtons] = [.left, .down, .right, .up, .west, .south, .east, .north, .rb, .lb]
        for button in analog { p.append(b.contains(button) ? 0xFF : 0x00) }
        p.append(UInt8((min(1, max(0, state.rightTrigger)) * 255).rounded()))
        p.append(UInt8((min(1, max(0, state.leftTrigger)) * 255).rounded()))
        p.append(contentsOf: [UInt8](repeating: 0, count: 12))   // two touch points
        p.appendLE(motion.timestampMicros)
        for f in [motion.accelX, motion.accelY, motion.accelZ, motion.gyroPitch, motion.gyroYaw, motion.gyroRoll] {
            p.appendLE(f)
        }
        return seal(p)
    }

    static func stickByte(_ v: Double) -> UInt8 {
        UInt8(min(255, max(0, (128 + min(1, max(-1, v)) * 127).rounded())))
    }

    private static func header(serverID: UInt32, type: MessageType) -> Data {
        var p = Data("DSUS".utf8)
        p.appendLE(protocolVersion)
        p.appendLE(UInt16(0))      // length, patched in seal()
        p.appendLE(UInt32(0))      // CRC, patched in seal()
        p.appendLE(serverID)
        p.appendLE(type.rawValue)
        return p
    }

    private static func appendSlot(_ p: inout Data, _ info: SlotInfo) {
        p.append(info.slot)
        p.append(info.connected ? 2 : 0)
        p.append(info.connected ? (info.hasGyro ? 2 : 1) : 0)
        p.append(info.connected ? 2 : 0)   // bluetooth
        p.append(contentsOf: info.mac.count == 6 ? info.mac : [0, 0, 0, 0, 0, 0])
        p.append(info.connected ? info.battery : 0)
    }

    private static func seal(_ packet: Data) -> Data {
        var p = packet
        let length = UInt16(p.count - 16)
        p[p.startIndex + 6] = UInt8(length & 0xFF)
        p[p.startIndex + 7] = UInt8(length >> 8)
        let crc = CRC32.checksum(p)
        p[p.startIndex + 8] = UInt8(crc & 0xFF)
        p[p.startIndex + 9] = UInt8((crc >> 8) & 0xFF)
        p[p.startIndex + 10] = UInt8((crc >> 16) & 0xFF)
        p[p.startIndex + 11] = UInt8(crc >> 24)
        return p
    }
}

/// zlib-compatible CRC-32 (polynomial 0xEDB88320).
public enum CRC32 {
    static let table: [UInt32] = (0..<256).map { i -> UInt32 in
        var c = UInt32(i)
        for _ in 0..<8 { c = (c & 1) != 0 ? (0xEDB8_8320 ^ (c >> 1)) : (c >> 1) }
        return c
    }

    public static func checksum(_ data: Data) -> UInt32 {
        var c: UInt32 = 0xFFFF_FFFF
        for byte in data { c = table[Int((c ^ UInt32(byte)) & 0xFF)] ^ (c >> 8) }
        return c ^ 0xFFFF_FFFF
    }
}
