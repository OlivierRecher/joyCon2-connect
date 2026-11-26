import CoreHID
import Foundation
import JoyCon2Kit

/// A system-wide game controller: a CoreHID virtual device that looks like an Xbox Series
/// controller on Bluetooth LE, which macOS's GameController driver, SDL and Steam all accept.
/// Needs the com.apple.developer.hid.virtual.device entitlement (paid Apple Developer team).
final class VirtualGamepad: @unchecked Sendable {
    enum Availability: Equatable { case unknown, available, missingEntitlement }

    /// Shared across pads: once creation is refused the entitlement is missing for the session.
    nonisolated(unsafe) static var availability: Availability = .unknown

    private let device: HIDVirtualDevice
    private let reports: AsyncStream<Data>.Continuation
    private let pump: Task<Void, Never>
    private let delegate: RumbleDelegate

    /// `onRumble(strong, weak)` is called when a game drives the motors.
    init?(player: Int, onRumble: @escaping @Sendable (Double, Double) -> Void) {
        let props = HIDVirtualDevice.Properties(
            descriptor: XboxBLE.reportDescriptor,
            vendorID: XboxBLE.vendorID,
            productID: XboxBLE.productID,
            transport: .bluetoothLowEnergy,
            product: "Xbox Wireless Controller",
            manufacturer: "Microsoft",
            versionNumber: 0x0517,
            serialNumber: "JC2-\(player + 1)",
            uniqueID: "joycon2connect.player\(player + 1)")
        guard let device = HIDVirtualDevice(properties: props) else {
            Self.availability = .missingEntitlement
            return nil
        }
        Self.availability = .available
        self.device = device
        let delegate = RumbleDelegate(onRumble: onRumble)
        self.delegate = delegate

        // Latest state wins: if CoreHID is momentarily slower than the controller, stale
        // reports are dropped instead of queuing latency.
        let (stream, continuation) = AsyncStream<Data>.makeStream(bufferingPolicy: .bufferingNewest(1))
        reports = continuation
        pump = Task(priority: .userInitiated) {
            await device.activate(delegate: delegate)
            for await report in stream {
                try? await device.dispatchInputReport(data: report, timestamp: SuspendingClock.now)
            }
        }
    }

    func send(_ state: GamepadState) {
        reports.yield(XboxBLE.inputReport(state))
    }

    deinit {
        reports.finish()
        pump.cancel()
    }
}

private final class RumbleDelegate: HIDVirtualDeviceDelegate {
    let onRumble: @Sendable (Double, Double) -> Void
    init(onRumble: @escaping @Sendable (Double, Double) -> Void) { self.onRumble = onRumble }

    func hidVirtualDevice(_ device: HIDVirtualDevice, receivedSetReportRequestOfType type: HIDReportType,
                          id: HIDReportID?, data: Data) async throws {
        guard type == .output else { return }
        var report = data
        if let id, id.rawValue == XboxBLE.rumbleReportID, report.first != XboxBLE.rumbleReportID {
            report.insert(XboxBLE.rumbleReportID, at: 0)
        }
        if let r = XboxBLE.rumble(fromOutput: report) { onRumble(r.strong, r.weak) }
    }

    func hidVirtualDevice(_ device: HIDVirtualDevice, receivedGetReportRequestOfType type: HIDReportType,
                          id: HIDReportID?, maxSize: Int) async throws -> Data {
        Data()
    }
}
