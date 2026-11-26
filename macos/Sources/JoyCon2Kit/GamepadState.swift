import Foundation

/// Output-side buttons, named by position (south = bottom face button) like Steam and Xbox.
public struct PadButtons: OptionSet, Sendable, Hashable, Codable {
    public let rawValue: UInt32
    public init(rawValue: UInt32) { self.rawValue = rawValue }

    public static let south = Self(rawValue: 1 << 0)
    public static let east = Self(rawValue: 1 << 1)
    public static let west = Self(rawValue: 1 << 2)
    public static let north = Self(rawValue: 1 << 3)
    public static let lb = Self(rawValue: 1 << 4)
    public static let rb = Self(rawValue: 1 << 5)
    public static let back = Self(rawValue: 1 << 6)
    public static let start = Self(rawValue: 1 << 7)
    public static let guide = Self(rawValue: 1 << 8)
    public static let ls = Self(rawValue: 1 << 9)
    public static let rs = Self(rawValue: 1 << 10)
    public static let up = Self(rawValue: 1 << 11)
    public static let down = Self(rawValue: 1 << 12)
    public static let left = Self(rawValue: 1 << 13)
    public static let right = Self(rawValue: 1 << 14)
    public static let share = Self(rawValue: 1 << 15)
    /// Extras with no standard slot; outputs may ignore them.
    public static let c = Self(rawValue: 1 << 16)
    public static let gl = Self(rawValue: 1 << 17)
    public static let gr = Self(rawValue: 1 << 18)
}

public struct StickValue: Equatable, Sendable {
    public var x: Double
    public var y: Double   // up positive
    public init(x: Double = 0, y: Double = 0) { self.x = x; self.y = y }
    public static let zero = StickValue()
}

/// Normalised controller state every output (virtual Xbox pad, DSU, UI) consumes.
public struct GamepadState: Equatable, Sendable {
    public var buttons: PadButtons = []
    public var leftStick: StickValue = .zero
    public var rightStick: StickValue = .zero
    public var leftTrigger: Double = 0   // 0...1
    public var rightTrigger: Double = 0
    public init() {}
}

/// IMU sample in the cemuhook/DSU frame (g and °/s).
public struct MotionSample: Equatable, Sendable {
    public var accelX: Float, accelY: Float, accelZ: Float
    public var gyroPitch: Float, gyroYaw: Float, gyroRoll: Float
    public var timestampMicros: UInt64

    public init(accelX: Float = 0, accelY: Float = 0, accelZ: Float = 0,
                gyroPitch: Float = 0, gyroYaw: Float = 0, gyroRoll: Float = 0, timestampMicros: UInt64 = 0) {
        self.accelX = accelX; self.accelY = accelY; self.accelZ = accelZ
        self.gyroPitch = gyroPitch; self.gyroYaw = gyroYaw; self.gyroRoll = gyroRoll
        self.timestampMicros = timestampMicros
    }
}
