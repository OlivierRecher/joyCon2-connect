import Foundation

/// Little-endian readers over `Data` that tolerate slices (non-zero startIndex)
/// and return 0 instead of trapping when a field is past the end.
extension Data {
    @inlinable func u8(_ offset: Int) -> UInt8 {
        guard offset >= 0, offset < count else { return 0 }
        return self[startIndex + offset]
    }

    @inlinable func u16(_ offset: Int) -> UInt16 {
        UInt16(u8(offset)) | UInt16(u8(offset + 1)) << 8
    }

    @inlinable func i16(_ offset: Int) -> Int16 {
        Int16(bitPattern: u16(offset))
    }

    @inlinable func u32(_ offset: Int) -> UInt32 {
        UInt32(u16(offset)) | UInt32(u16(offset + 2)) << 16
    }

    /// Two packed 12-bit values (stick axes): `x = v & 0xFFF`, `y = v >> 12`.
    @inlinable func packed12(_ offset: Int) -> (x: Int, y: Int) {
        let v = UInt32(u8(offset)) | UInt32(u8(offset + 1)) << 8 | UInt32(u8(offset + 2)) << 16
        return (Int(v & 0xFFF), Int((v >> 12) & 0xFFF))
    }

    /// Hex string, lowercase, no separators.
    public var hex: String { map { String(format: "%02x", $0) }.joined() }

    /// Parses a hex string ("0a1b…", spaces allowed). Returns nil on odd length or bad digits.
    public init?(hex: String) {
        let clean = hex.filter { !$0.isWhitespace }
        guard clean.count % 2 == 0 else { return nil }
        var bytes = [UInt8]()
        bytes.reserveCapacity(clean.count / 2)
        var index = clean.startIndex
        while index < clean.endIndex {
            let next = clean.index(index, offsetBy: 2)
            guard let byte = UInt8(clean[index..<next], radix: 16) else { return nil }
            bytes.append(byte)
            index = next
        }
        self.init(bytes)
    }
}

extension Data {
    mutating func appendLE(_ value: UInt16) {
        append(UInt8(value & 0xFF)); append(UInt8(value >> 8))
    }

    mutating func appendLE(_ value: UInt32) {
        appendLE(UInt16(value & 0xFFFF)); appendLE(UInt16(value >> 16))
    }

    mutating func appendLE(_ value: UInt64) {
        appendLE(UInt32(value & 0xFFFF_FFFF)); appendLE(UInt32(value >> 32))
    }

    mutating func appendLE(_ value: Float) {
        appendLE(value.bitPattern)
    }
}
