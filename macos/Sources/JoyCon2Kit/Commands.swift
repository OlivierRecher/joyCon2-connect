import Foundation

/// Builders for the 8-byte-header command protocol (docs/PROTOCOL.md#commandes).
public enum Switch2Command {
    public static let transportBLE: UInt8 = 0x01
    public static let transportUSB: UInt8 = 0x00

    public static func frame(_ id: UInt8, _ sub: UInt8, data: Data = Data(),
                             transport: UInt8 = transportBLE) -> Data {
        var out = Data([id, 0x91, transport, sub, 0x00, UInt8(data.count), 0x00, 0x00])
        out.append(data)
        return out
    }

    /// Player LEDs: bits 0-3 light P1-P4, bits 4-7 make them flash.
    public static func playerLEDs(_ mask: UInt8) -> Data {
        frame(0x09, 0x07, data: Data([mask, 0, 0, 0, 0, 0, 0, 0]))
    }

    /// Console-style LED pattern for a 0-based player index.
    public static func ledMask(player: Int) -> UInt8 {
        let patterns: [UInt8] = [0x01, 0x03, 0x07, 0x0F, 0x09, 0x05, 0x0D, 0x06]
        return patterns[max(0, player) % patterns.count]
    }

    public static func featureMask(_ flags: UInt8) -> Data {
        frame(0x0C, 0x02, data: Data([flags, 0, 0, 0]))
    }

    public static func featureEnable(_ flags: UInt8) -> Data {
        frame(0x0C, 0x04, data: Data([flags, 0, 0, 0]))
    }

    /// Built-in vibration sample: 0x03 = connection click, 0x04 = low-battery beep, 0x00 stops.
    public static func vibrationSample(_ id: UInt8) -> Data {
        frame(0x0A, 0x02, data: Data([id, 0, 0, 0]))
    }

    /// Flash read; `length` must not exceed 0x4F over Bluetooth.
    public static func memoryRead(address: UInt32, length: UInt8,
                                  transport: UInt8 = transportBLE) -> Data {
        var payload = Data([length, 0x7E, 0x00, 0x00])
        payload.appendLE(address)
        return frame(0x02, 0x04, data: payload, transport: transport)
    }

    // MARK: Application-level pairing (command 0x15)

    /// `hostLE` is the host Bluetooth address, least significant byte first.
    public static func pairSetAddress(hostLE: [UInt8]) -> Data {
        precondition(hostLE.count == 6)
        var payload = Data([0x00, 0x02])
        payload.append(contentsOf: hostLE)
        payload.append(contentsOf: hostLE)
        return frame(0x15, 0x01, data: payload)
    }

    /// Host key half (A1). Any 16 bytes work: the controller answers with its fixed
    /// B1 and both sides derive LTK = A1 ^ B1. Value proven on macOS by switch2mac.
    public static let pairingKeyA1: [UInt8] = [0xEA, 0xBD, 0x47, 0x13, 0x89, 0x35, 0x42, 0xC6,
                                               0x79, 0xEE, 0x07, 0xF2, 0x53, 0x2C, 0x6C, 0x31]
    /// Challenge (A2) the controller encrypts with the LTK to prove it.
    public static let pairingChallengeA2: [UInt8] = [0x40, 0xB0, 0x8A, 0x5F, 0xCD, 0x1F, 0x9B, 0x41,
                                                     0x12, 0x5C, 0xAC, 0xC6, 0x3F, 0x38, 0xA0, 0x73]

    public static func pairKey() -> Data { frame(0x15, 0x04, data: Data([0x00] + pairingKeyA1)) }
    public static func pairChallenge() -> Data { frame(0x15, 0x02, data: Data([0x00] + pairingChallengeA2)) }
    public static func pairFinish() -> Data { frame(0x15, 0x03, data: Data([0x00])) }

    /// Parses "AA:BB:CC:DD:EE:FF" into little-endian bytes for `pairSetAddress`.
    public static func hostAddressLE(_ string: String) -> [UInt8]? {
        let parts = string.split(whereSeparator: { $0 == ":" || $0 == "-" }).compactMap { UInt8($0, radix: 16) }
        guard parts.count == 6 else { return nil }
        return parts.reversed()
    }
}

/// A reply on the command-response characteristic.
public struct CommandResponse: Equatable, Sendable {
    public let id: UInt8
    public let subcommand: UInt8
    /// Byte 1: 0x01 = reply to our request (0x02 has been seen as an error/status reply).
    public let status: UInt8
    public let payload: Data

    public init?(_ data: Data) {
        guard data.count >= 8 else { return nil }
        id = data.u8(0)
        status = data.u8(1)
        subcommand = data.u8(3)
        payload = Data(data.dropFirst(8))
    }

    public var isSuccess: Bool { status == 0x01 }

    /// For a 0x02/0x04 memory read: the echoed address and the bytes read.
    public var memoryRead: (address: UInt32, bytes: Data)? {
        guard id == 0x02, subcommand == 0x04, payload.count >= 8 else { return nil }
        let length = Int(payload.u8(0))
        let address = payload.u32(4)
        let available = payload.count - 8
        guard available >= length else { return nil }
        return (address, Data(payload.dropFirst(8).prefix(length)))
    }
}
