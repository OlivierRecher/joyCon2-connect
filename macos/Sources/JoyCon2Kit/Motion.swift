import Foundation

/// Switch 2 IMU → DSU frame. Scales: accel 4096 LSB/g, gyro 2000/32768 °/s per LSB.
/// Axis signs from joycon2android, verified against Dolphin's pointer (docs/PROTOCOL.md#mouvement-dsu).
public enum MotionConverter {
    public static let gPerLSB: Float = 1.0 / 4096.0
    public static let dpsPerLSB: Float = 2000.0 / 32768.0

    public static func convert(accel a: (x: Int16, y: Int16, z: Int16),
                               gyro g: (x: Int16, y: Int16, z: Int16),
                               timestampMicros: UInt64) -> MotionSample {
        MotionSample(
            accelX: -Float(a.x) * gPerLSB,
            accelY: -Float(a.z) * gPerLSB,
            accelZ: Float(a.y) * gPerLSB,
            gyroPitch: Float(g.x) * dpsPerLSB,
            gyroYaw: -Float(g.z) * dpsPerLSB,
            gyroRoll: Float(g.y) * dpsPerLSB,
            timestampMicros: timestampMicros)
    }
}

/// Learns the gyro's resting offset whenever the controller stays still (~2 s at 120 Hz),
/// like the console does, so pointers don't drift.
public struct GyroBiasCalibrator: Sendable {
    public private(set) var bias: (x: Int32, y: Int32, z: Int32) = (0, 0, 0)
    private var count = 0
    private var sum: (Int64, Int64, Int64) = (0, 0, 0)
    private var minV: (Int32, Int32, Int32) = (0, 0, 0)
    private var maxV: (Int32, Int32, Int32) = (0, 0, 0)
    let windowSize: Int
    let maxSpread: Int32

    public init(windowSize: Int = 200, maxSpread: Int32 = 40) {
        self.windowSize = windowSize
        self.maxSpread = maxSpread
    }

    public mutating func process(_ g: (x: Int16, y: Int16, z: Int16)) -> (x: Int16, y: Int16, z: Int16) {
        let v = (Int32(g.x), Int32(g.y), Int32(g.z))
        if count == 0 {
            minV = v; maxV = v; sum = (0, 0, 0)
        } else {
            minV = (min(minV.0, v.0), min(minV.1, v.1), min(minV.2, v.2))
            maxV = (max(maxV.0, v.0), max(maxV.1, v.1), max(maxV.2, v.2))
        }
        sum = (sum.0 + Int64(v.0), sum.1 + Int64(v.1), sum.2 + Int64(v.2))
        count += 1
        if count >= windowSize {
            let spread = max(maxV.0 - minV.0, maxV.1 - minV.1, maxV.2 - minV.2)
            if spread <= maxSpread {
                let n = Int64(count)
                bias = (Int32(sum.0 / n), Int32(sum.1 / n), Int32(sum.2 / n))
            }
            count = 0
        }
        func clamp(_ x: Int32) -> Int16 { Int16(max(Int32(Int16.min), min(Int32(Int16.max), x))) }
        return (clamp(v.0 - bias.x), clamp(v.1 - bias.y), clamp(v.2 - bias.z))
    }
}

/// Turns the Joy-Con 2 optical sensor's wrapping counters into pointer deltas.
public struct OpticalMouseTracker: Sendable {
    private var last: (x: UInt16, y: UInt16)?
    /// Lift distance above which the sensor has lost the surface (~150 on a desk, ~3100 lifted).
    public var liftThreshold: UInt16 = 1000

    public init() {}

    /// Returns the movement since the previous report, or nil while lifted / on the first sample.
    public mutating func delta(x: UInt16, y: UInt16, distance: UInt16) -> (dx: Int, dy: Int)? {
        defer { last = (x, y) }
        guard distance < liftThreshold, let last else { return nil }
        let dx = Int(Int16(bitPattern: x &- last.x))
        let dy = Int(Int16(bitPattern: y &- last.y))
        return (dx, dy)
    }

    public mutating func reset() { last = nil }
}
