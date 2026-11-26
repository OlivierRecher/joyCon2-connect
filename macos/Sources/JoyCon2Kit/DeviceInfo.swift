import Foundation

/// Factory block at 0x013000 (serial, ids, shell colours).
public struct DeviceInfo: Equatable, Sendable {
    public struct RGB: Equatable, Sendable, Codable {
        public let r: UInt8, g: UInt8, b: UInt8
        public var hex: String { String(format: "%02x%02x%02x", r, g, b) }
    }

    public let serialNumber: String
    public let vendorID: UInt16
    public let productID: UInt16
    public let bodyColor: RGB
    public let buttonColor: RGB
    /// Per-side accent colour (blue left / coral right on stock Joy-Cons).
    public let highlightColor: RGB
    public let gripColor: RGB

    public var model: ControllerModel? { ControllerModel(rawValue: productID) }

    /// `bytes` are the data read from `Switch2Memory.deviceInfo` (at least 0x25 bytes).
    public init?(bytes: Data) {
        guard bytes.count >= 0x25 else { return nil }
        let serialBytes = (2..<0x12).map { bytes.u8($0) }.prefix { $0 != 0 }
        serialNumber = String(decoding: serialBytes, as: UTF8.self)
        vendorID = bytes.u16(0x12)
        productID = bytes.u16(0x14)
        func rgb(_ o: Int) -> RGB { RGB(r: bytes.u8(o), g: bytes.u8(o + 1), b: bytes.u8(o + 2)) }
        bodyColor = rgb(0x19)
        buttonColor = rgb(0x1C)
        highlightColor = rgb(0x1F)
        gripColor = rgb(0x22)
    }
}
