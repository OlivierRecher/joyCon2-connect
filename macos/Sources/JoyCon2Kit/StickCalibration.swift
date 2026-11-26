import Foundation

/// Stick calibration: centre and the span above / below it, per axis (raw 12-bit units).
public struct StickCalibration: Equatable, Sendable, Codable {
    public var centerX: Int, centerY: Int
    public var aboveX: Int, aboveY: Int
    public var belowX: Int, belowY: Int

    public init(centerX: Int, centerY: Int, aboveX: Int, aboveY: Int, belowX: Int, belowY: Int) {
        self.centerX = centerX; self.centerY = centerY
        self.aboveX = aboveX; self.aboveY = aboveY
        self.belowX = belowX; self.belowY = belowY
    }

    /// Spans seeded just under the smallest travel measured on Joy-Con 2 sticks, so full
    /// tilt works before anything is learned.
    public static let defaultSpan = 1150
    public static let `default` = StickCalibration(centerX: 2048, centerY: 2048,
                                                   aboveX: defaultSpan, aboveY: defaultSpan,
                                                   belowX: defaultSpan, belowY: defaultSpan)

    /// Decodes the 9 calibration bytes. Returns nil when the slot is blank (FF FF FF) or absurd.
    public init?(bytes: Data) {
        guard bytes.count >= 9 else { return nil }
        if (0..<3).allSatisfy({ bytes.u8($0) == 0xFF }) { return nil }
        let c = bytes.packed12(0), a = bytes.packed12(3), b = bytes.packed12(6)
        self.init(centerX: c.x, centerY: c.y, aboveX: a.x, aboveY: a.y, belowX: b.x, belowY: b.y)
        guard isPlausible else { return nil }
    }

    /// A user calibration block starts with the magic `B2 A1`.
    public init?(userBlock bytes: Data) {
        guard bytes.count >= 11, bytes.u8(0) == 0xB2, bytes.u8(1) == 0xA1 else { return nil }
        self.init(bytes: Data(bytes.dropFirst(2)))
    }

    var isPlausible: Bool {
        let centres = [centerX, centerY].allSatisfy { (1000...3100).contains($0) }
        let spans = [aboveX, aboveY, belowX, belowY].allSatisfy { (400...2047).contains($0) }
        return centres && spans
    }

    /// Per-axis normalisation to -1...1 (y up positive), no dead zone.
    public func normalize(x rawX: Int, y rawY: Int) -> (x: Double, y: Double) {
        (Self.axis(rawX, centerX, aboveX, belowX), Self.axis(rawY, centerY, aboveY, belowY))
    }

    static func axis(_ raw: Int, _ center: Int, _ above: Int, _ below: Int) -> Double {
        let d = Double(raw - center)
        let v: Double
        if d > 0 { v = above > 0 ? d / Double(above) : 0 }
        else { v = below > 0 ? d / Double(below) : 0 }
        return min(1, max(-1, v))
    }
}

/// Wraps a calibration and keeps it honest at runtime: without a factory calibration it
/// learns the centre from the first still window; spans only ever widen to the furthest
/// reading seen, so a stick that travels further than its calibration still reaches 1.0.
public struct AdaptiveStickCalibrator: Sendable {
    public private(set) var calibration: StickCalibration
    public private(set) var isFactory: Bool
    private var learningCenter: Bool
    private var window: [(Int, Int)] = []

    static let windowSize = 30
    static let stillTolerance = 24

    public init(factory: StickCalibration?) {
        calibration = factory ?? .default
        isFactory = factory != nil
        learningCenter = factory == nil
    }

    public mutating func setFactory(_ factory: StickCalibration) {
        calibration = factory
        isFactory = true
        learningCenter = false
        window.removeAll()
    }

    public mutating func process(x: Int, y: Int) -> (x: Double, y: Double) {
        if learningCenter { learnCenter(x, y) }
        widen(x, y)
        return calibration.normalize(x: x, y: y)
    }

    private mutating func learnCenter(_ x: Int, _ y: Int) {
        window.append((x, y))
        if window.count > Self.windowSize { window.removeFirst() }
        guard window.count == Self.windowSize else { return }
        let xs = window.map(\.0), ys = window.map(\.1)
        guard let minX = xs.min(), let maxX = xs.max(), let minY = ys.min(), let maxY = ys.max(),
              maxX - minX <= Self.stillTolerance, maxY - minY <= Self.stillTolerance else { return }
        calibration.centerX = xs.reduce(0, +) / xs.count
        calibration.centerY = ys.reduce(0, +) / ys.count
        learningCenter = false
        window.removeAll()
    }

    private mutating func widen(_ x: Int, _ y: Int) {
        guard !learningCenter else { return }
        let dx = x - calibration.centerX, dy = y - calibration.centerY
        // Ignore readings beyond any physical stick (glitched packets).
        guard abs(dx) < 2000, abs(dy) < 2000 else { return }
        if dx > calibration.aboveX { calibration.aboveX = dx }
        if -dx > calibration.belowX { calibration.belowX = -dx }
        if dy > calibration.aboveY { calibration.aboveY = dy }
        if -dy > calibration.belowY { calibration.belowY = -dy }
    }
}

/// Radial dead zone plus an outer rim that counts as full tilt
/// (Joy-Con 2 sticks rarely reach their calibrated span on every axis).
public struct StickShaper: Sendable, Equatable, Codable {
    public var deadZone: Double
    public var rim: Double

    public init(deadZone: Double = 0.08, rim: Double = 0.10) {
        self.deadZone = deadZone
        self.rim = rim
    }

    public func shape(x: Double, y: Double) -> (x: Double, y: Double) {
        let m = (x * x + y * y).squareRoot()
        guard m > deadZone, m > 0 else { return (0, 0) }
        let usable = max(0.01, 1 - deadZone - rim)
        let scaled = min(1, (m - deadZone) / usable)
        return (x / m * scaled, y / m * scaled)
    }
}
