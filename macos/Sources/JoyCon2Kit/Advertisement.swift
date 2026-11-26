import Foundation

/// Nintendo manufacturer data broadcast by a Switch 2 controller.
public struct Switch2Advertisement: Equatable, Sendable {
    public let productID: UInt16
    public let model: ControllerModel
    /// Host address the controller is bonded to, most significant byte first.
    /// `nil` when the controller is in pairing mode (SYNC held).
    public let hostAddress: [UInt8]?
    /// The controller is advertising to wake a console (byte 9 = 0x81).
    public let isWakeConsole: Bool

    public var isPairingMode: Bool { hostAddress == nil }

    public var hostAddressString: String? {
        hostAddress.map { $0.map { String(format: "%02X", $0) }.joined(separator: ":") }
    }

    /// Parses manufacturer data. `data` must start *after* the 2-byte company id
    /// (WinRT style); use `parse(coreBluetoothManufacturerData:)` for CoreBluetooth.
    public static func parse(payload data: Data) -> Switch2Advertisement? {
        guard data.count >= 16 else { return nil }
        guard data.u16(3) == ControllerModel.vendorID else { return nil }
        let pid = data.u16(5)
        guard let model = ControllerModel(rawValue: pid) else { return nil }
        let raw = (10..<16).map { data.u8($0) }
        let host: [UInt8]? = raw.allSatisfy { $0 == 0 } ? nil : Array(raw.reversed())
        return Switch2Advertisement(productID: pid, model: model, hostAddress: host,
                                    isWakeConsole: data.u8(9) == 0x81)
    }

    /// CoreBluetooth hands over the whole blob, company id included.
    public static func parse(coreBluetoothManufacturerData data: Data) -> Switch2Advertisement? {
        guard data.count >= 2, data.u16(0) == ControllerModel.companyID else { return nil }
        return parse(payload: data.dropFirst(2))
    }

    /// True when this controller wants to reconnect to the given host.
    public func isBonded(to host: [UInt8]?) -> Bool {
        guard let host, let hostAddress else { return false }
        return host == hostAddress
    }
}
