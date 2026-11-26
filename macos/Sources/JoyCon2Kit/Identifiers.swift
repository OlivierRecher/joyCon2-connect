import Foundation

/// Switch 2 controller models, keyed by USB/BLE product id.
public enum ControllerModel: UInt16, Sendable, CaseIterable, Codable {
    case joyConRight = 0x2066
    case joyConLeft = 0x2067
    case proController = 0x2069
    case gameCube = 0x2073

    public static let vendorID: UInt16 = 0x057E
    /// Bluetooth SIG company id carried in the advertisement manufacturer data.
    public static let companyID: UInt16 = 0x0553

    public var displayName: String {
        switch self {
        case .joyConLeft: return "Joy-Con 2 (G)"
        case .joyConRight: return "Joy-Con 2 (D)"
        case .proController: return "Manette Pro 2"
        case .gameCube: return "Manette GameCube"
        }
    }

    public var isJoyCon: Bool { self == .joyConLeft || self == .joyConRight }

    /// Feature mask written with command 0x0C (values the console uses).
    /// 0xFF makes Joy-Cons report phantom ZL/ZR, so bits are chosen explicitly.
    public var featureFlags: UInt8 {
        switch self {
        case .joyConLeft, .joyConRight: return 0x37  // buttons, sticks, IMU, mouse, battery current
        case .proController: return 0x2F
        case .gameCube: return 0x27
        }
    }

    /// GATT characteristic that takes HD-rumble packets for this model.
    public var vibrationCharacteristic: String {
        switch self {
        case .joyConLeft: return Switch2GATT.vibrationJoyConLeft
        case .joyConRight: return Switch2GATT.vibrationJoyConRight
        case .proController: return Switch2GATT.vibrationPro
        case .gameCube: return Switch2GATT.vibrationGameCube
        }
    }
}

/// GATT identifiers (see docs/PROTOCOL.md). Strings so the kit has no CoreBluetooth dependency.
public enum Switch2GATT {
    public static let hidService = "AB7DE9BE-89FE-49AD-828F-118F09DF7FD0"
    public static let inputReport = "AB7DE9BE-89FE-49AD-828F-118F09DF7FD2"
    public static let commandWrite = "649D4AC9-8EB7-4E6C-AF44-1EA54FE5F005"
    public static let commandResponse = "C765A961-D9D8-4D36-A20A-5315B111836A"
    public static let vibrationJoyConLeft = "289326CB-A471-485D-A8F4-240C14F18241"
    public static let vibrationJoyConRight = "FA19B0FB-CD1F-46A7-84A1-BBB09E00C149"
    public static let vibrationPro = "CC483F51-9258-427D-A939-630C31F72B05"
    public static let vibrationGameCube = "3F8FB670-AB25-45BF-B540-38C72834D064"

    public static let all: [String] = [
        inputReport, commandWrite, commandResponse,
        vibrationJoyConLeft, vibrationJoyConRight, vibrationPro, vibrationGameCube,
    ]
}

/// Addresses in the controller's 2 MB flash.
public enum Switch2Memory {
    public static let deviceInfo: UInt32 = 0x0001_3000
    public static let factoryStick1: UInt32 = 0x0001_30A8
    public static let factoryStick2: UInt32 = 0x0001_30E8
    /// User calibrations start with the magic `B2 A1`; the 9 calibration bytes follow.
    public static let userStick1: UInt32 = 0x001F_C040
    public static let userStick2: UInt32 = 0x001F_C060
    public static let gameCubeTriggers: UInt32 = 0x0001_3140
}
