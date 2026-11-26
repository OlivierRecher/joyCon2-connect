import Foundation

/// Raw Switch 2 button bits (u32 LE at offset 0x04 of input report 0x05).
public struct Switch2Buttons: OptionSet, Sendable, Hashable {
    public let rawValue: UInt32
    public init(rawValue: UInt32) { self.rawValue = rawValue }

    public static let y = Self(rawValue: 0x0000_0001)
    public static let x = Self(rawValue: 0x0000_0002)
    public static let b = Self(rawValue: 0x0000_0004)
    public static let a = Self(rawValue: 0x0000_0008)
    public static let srRight = Self(rawValue: 0x0000_0010)
    public static let slRight = Self(rawValue: 0x0000_0020)
    public static let r = Self(rawValue: 0x0000_0040)
    public static let zr = Self(rawValue: 0x0000_0080)
    public static let minus = Self(rawValue: 0x0000_0100)
    public static let plus = Self(rawValue: 0x0000_0200)
    public static let rightStick = Self(rawValue: 0x0000_0400)
    public static let leftStick = Self(rawValue: 0x0000_0800)
    public static let home = Self(rawValue: 0x0000_1000)
    public static let capture = Self(rawValue: 0x0000_2000)
    public static let c = Self(rawValue: 0x0000_4000)
    public static let down = Self(rawValue: 0x0001_0000)
    public static let up = Self(rawValue: 0x0002_0000)
    public static let right = Self(rawValue: 0x0004_0000)
    public static let left = Self(rawValue: 0x0008_0000)
    public static let srLeft = Self(rawValue: 0x0010_0000)
    public static let slLeft = Self(rawValue: 0x0020_0000)
    public static let l = Self(rawValue: 0x0040_0000)
    public static let zl = Self(rawValue: 0x0080_0000)
    public static let gr = Self(rawValue: 0x0100_0000)
    public static let gl = Self(rawValue: 0x0200_0000)
}

/// Input report 0x05, common to every Switch 2 controller (docs/PROTOCOL.md#rapport-dentrée-0x05).
public struct InputReport: Equatable, Sendable {
    public static let minimumLength = 0x3C

    public let counter: UInt32
    public let buttons: Switch2Buttons
    public let leftStickRaw: (x: Int, y: Int)
    public let rightStickRaw: (x: Int, y: Int)
    /// Optical sensor (Joy-Con 2): free-running u16 counters, surface quality, lift distance.
    public let mouseX: UInt16, mouseY: UInt16, mouseQuality: UInt16, mouseDistance: UInt16
    public let magnetometer: (x: Int16, y: Int16, z: Int16)
    public let batteryMillivolts: UInt16
    public let chargeState: UInt8
    public let batteryCurrent: Int16
    public let motionTimestamp: UInt32
    public let temperatureRaw: Int16
    public let accel: (x: Int16, y: Int16, z: Int16)
    public let gyro: (x: Int16, y: Int16, z: Int16)
    public let leftTriggerRaw: UInt8
    public let rightTriggerRaw: UInt8

    public init?(_ d: Data) {
        guard d.count >= Self.minimumLength else { return nil }
        counter = d.u32(0x00)
        buttons = Switch2Buttons(rawValue: d.u32(0x04))
        leftStickRaw = d.packed12(0x0A)
        rightStickRaw = d.packed12(0x0D)
        mouseX = d.u16(0x10); mouseY = d.u16(0x12)
        mouseQuality = d.u16(0x14); mouseDistance = d.u16(0x16)
        magnetometer = (d.i16(0x19), d.i16(0x1B), d.i16(0x1D))
        batteryMillivolts = d.u16(0x1F)
        chargeState = d.u8(0x21)
        batteryCurrent = d.i16(0x22)
        motionTimestamp = d.u32(0x2A)
        temperatureRaw = d.i16(0x2E)
        accel = (d.i16(0x30), d.i16(0x32), d.i16(0x34))
        gyro = (d.i16(0x36), d.i16(0x38), d.i16(0x3A))
        leftTriggerRaw = d.u8(0x3C)   // 0 when the report is shorter
        rightTriggerRaw = d.u8(0x3D)
    }

    public static func == (a: InputReport, b: InputReport) -> Bool {
        a.counter == b.counter && a.buttons == b.buttons
            && a.leftStickRaw == b.leftStickRaw && a.rightStickRaw == b.rightStickRaw
            && a.accel == b.accel && a.gyro == b.gyro && a.batteryMillivolts == b.batteryMillivolts
    }

    /// The raw position of a Joy-Con's single stick: the left unit reports it in the
    /// first field, the right unit in the second.
    public func mainStickRaw(for model: ControllerModel) -> (x: Int, y: Int) {
        model == .joyConRight ? rightStickRaw : leftStickRaw
    }
}

/// Battery percentage from the reported voltage. The voltage reads ~0.6 V under the cell's;
/// table measured on Joy-Con 2 by joycon2android over a full 26.6 h discharge (2026-11-19).
public enum BatteryGauge {
    static let table: [(mv: Int, percent: Int)] = [
        (3685, 100), (3592, 90), (3503, 80), (3423, 70), (3345, 60), (3279, 50), (3242, 40),
        (3212, 30), (3178, 20), (3135, 12), (3127, 8), (3090, 5), (2997, 3), (2804, 1), (2390, 0),
    ]

    public static func percent(millivolts mv: Int) -> Int {
        guard mv > 0 else { return 0 }
        if mv >= table[0].mv { return 100 }
        for i in 1..<table.count where mv >= table[i].mv {
            let hi = table[i - 1], lo = table[i]
            let t = Double(mv - lo.mv) / Double(hi.mv - lo.mv)
            return Int((Double(lo.percent) + t * Double(hi.percent - lo.percent)).rounded())
        }
        return 0
    }

    /// The charge byte rises while a USB source is attached (0x34 observed); 0x20 when full.
    public static func isCharging(chargeState: UInt8, current: Int16) -> Bool {
        current > 0 || chargeState > 0x20
    }
}
