import Foundation

/// How physical controllers are presented as one virtual pad.
public enum PadLayout: String, Sendable, Codable, CaseIterable {
    /// Pro Controller 2 or GameCube pad.
    case full
    /// A left + right Joy-Con pair held like one controller.
    case dual
    /// A lone left Joy-Con held sideways.
    case singleLeft
    /// A lone right Joy-Con held sideways.
    case singleRight
}

/// One controller's input after stick calibration, before layout mapping.
public struct CalibratedInput: Equatable, Sendable {
    public var buttons: Switch2Buttons
    /// For a Joy-Con, `leftStick` is its only stick regardless of side.
    public var leftStick: StickValue
    public var rightStick: StickValue
    public var leftTrigger: Double
    public var rightTrigger: Double

    public init(buttons: Switch2Buttons = [], leftStick: StickValue = .zero, rightStick: StickValue = .zero,
                leftTrigger: Double = 0, rightTrigger: Double = 0) {
        self.buttons = buttons; self.leftStick = leftStick; self.rightStick = rightStick
        self.leftTrigger = leftTrigger; self.rightTrigger = rightTrigger
    }
}

/// Switch layout → positional pad (docs/PROTOCOL.md#correspondance-des-boutons-positionnelle).
public enum ControllerMapper {

    public static func full(_ i: CalibratedInput, analogTriggers: Bool = false) -> GamepadState {
        var s = GamepadState()
        let b = i.buttons
        var o: PadButtons = []
        if b.contains(.b) { o.insert(.south) }
        if b.contains(.a) { o.insert(.east) }
        if b.contains(.y) { o.insert(.west) }
        if b.contains(.x) { o.insert(.north) }
        if b.contains(.l) { o.insert(.lb) }
        if b.contains(.r) { o.insert(.rb) }
        o.formUnion(commonLeft(b))
        o.formUnion(commonRight(b))
        s.buttons = o
        s.leftStick = i.leftStick
        s.rightStick = i.rightStick
        if analogTriggers {
            s.leftTrigger = max(i.leftTrigger, b.contains(.zl) ? 1 : 0)
            s.rightTrigger = max(i.rightTrigger, b.contains(.zr) ? 1 : 0)
        } else {
            s.leftTrigger = b.contains(.zl) ? 1 : 0
            s.rightTrigger = b.contains(.zr) ? 1 : 0
        }
        return s
    }

    public static func dual(left: CalibratedInput?, right: CalibratedInput?) -> GamepadState {
        var s = GamepadState()
        var o: PadButtons = []
        if let l = left {
            let b = l.buttons
            if b.contains(.l) { o.insert(.lb) }
            o.formUnion(commonLeft(b))
            s.leftStick = l.leftStick
            s.leftTrigger = b.contains(.zl) ? 1 : 0
        }
        if let r = right {
            let b = r.buttons
            if b.contains(.b) { o.insert(.south) }
            if b.contains(.a) { o.insert(.east) }
            if b.contains(.y) { o.insert(.west) }
            if b.contains(.x) { o.insert(.north) }
            if b.contains(.r) { o.insert(.rb) }
            o.formUnion(commonRight(b))
            s.rightStick = r.leftStick
            s.rightTrigger = b.contains(.zr) ? 1 : 0
        }
        s.buttons = o
        return s
    }

    /// Left Joy-Con turned a quarter counter-clockwise (rail up, stick on the left).
    public static func singleLeft(_ i: CalibratedInput) -> GamepadState {
        var s = GamepadState()
        let b = i.buttons
        var o: PadButtons = []
        if b.contains(.up) { o.insert(.west) }
        if b.contains(.right) { o.insert(.north) }
        if b.contains(.down) { o.insert(.east) }
        if b.contains(.left) { o.insert(.south) }
        if b.contains(.slLeft) { o.insert(.lb) }
        if b.contains(.srLeft) { o.insert(.rb) }
        if b.contains(.minus) { o.insert(.start) }
        if b.contains(.capture) { o.insert(.back) }
        if b.contains(.leftStick) { o.insert(.ls) }
        s.buttons = o
        s.leftStick = StickValue(x: -i.leftStick.y, y: i.leftStick.x)
        s.leftTrigger = b.contains(.zl) ? 1 : 0
        s.rightTrigger = b.contains(.l) ? 1 : 0
        return s
    }

    /// Right Joy-Con turned a quarter clockwise (rail up, stick on the left).
    public static func singleRight(_ i: CalibratedInput) -> GamepadState {
        var s = GamepadState()
        let b = i.buttons
        var o: PadButtons = []
        if b.contains(.x) { o.insert(.east) }
        if b.contains(.a) { o.insert(.south) }
        if b.contains(.b) { o.insert(.west) }
        if b.contains(.y) { o.insert(.north) }
        if b.contains(.slRight) { o.insert(.lb) }
        if b.contains(.srRight) { o.insert(.rb) }
        if b.contains(.plus) { o.insert(.start) }
        if b.contains(.home) { o.insert(.guide) }
        if b.contains(.c) { o.insert(.back) }
        if b.contains(.rightStick) { o.insert(.ls) }
        s.buttons = o
        s.leftStick = StickValue(x: i.leftStick.y, y: -i.leftStick.x)
        s.leftTrigger = b.contains(.r) ? 1 : 0
        s.rightTrigger = b.contains(.zr) ? 1 : 0
        return s
    }

    private static func commonLeft(_ b: Switch2Buttons) -> PadButtons {
        var o: PadButtons = []
        if b.contains(.minus) { o.insert(.back) }
        if b.contains(.capture) { o.insert(.share) }
        if b.contains(.leftStick) { o.insert(.ls) }
        if b.contains(.up) { o.insert(.up) }
        if b.contains(.down) { o.insert(.down) }
        if b.contains(.left) { o.insert(.left) }
        if b.contains(.right) { o.insert(.right) }
        if b.contains(.gl) { o.insert(.gl) }
        return o
    }

    private static func commonRight(_ b: Switch2Buttons) -> PadButtons {
        var o: PadButtons = []
        if b.contains(.plus) { o.insert(.start) }
        if b.contains(.home) { o.insert(.guide) }
        if b.contains(.rightStick) { o.insert(.rs) }
        if b.contains(.c) { o.insert(.c) }
        if b.contains(.gr) { o.insert(.gr) }
        return o
    }
}
