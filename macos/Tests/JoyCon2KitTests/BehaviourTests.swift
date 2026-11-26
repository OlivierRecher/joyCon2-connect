import Foundation
import XCTest
@testable import JoyCon2Kit

final class BehaviourTests: XCTestCase {

    func testAdaptiveCalibratorLearnsCentreFromStillWindow() {
        var c = AdaptiveStickCalibrator(factory: nil)
        for _ in 0..<AdaptiveStickCalibrator.windowSize { _ = c.process(x: 2100, y: 1990) }
        XCTAssertEqual(c.calibration.centerX, 2100)
        XCTAssertEqual(c.calibration.centerY, 1990)
        let n = c.process(x: 2100, y: 1990)
        XCTAssertEqual(n.x, 0); XCTAssertEqual(n.y, 0)
    }

    func testAdaptiveCalibratorDoesNotLearnWhileMoving() {
        var c = AdaptiveStickCalibrator(factory: nil)
        for i in 0..<60 { _ = c.process(x: 2048 + (i % 2 == 0 ? 400 : -400), y: 2048) }
        XCTAssertEqual(c.calibration.centerX, 2048)
    }

    func testAdaptiveCalibratorWidensSpan() {
        let factory = StickCalibration(centerX: 2000, centerY: 2000, aboveX: 1000, aboveY: 1000, belowX: 1000, belowY: 1000)
        var c = AdaptiveStickCalibrator(factory: factory)
        XCTAssertEqual(c.process(x: 3200, y: 2000).x, 1)
        XCTAssertEqual(c.calibration.aboveX, 1200)
        XCTAssertEqual(c.process(x: 2600, y: 2000).x, 0.5, accuracy: 1e-9)
    }

    func testCalibrationRejectsGarbage() {
        XCTAssertNil(StickCalibration(bytes: Data([0, 0, 0, 0, 0, 0, 0, 0, 0])))
        XCTAssertNil(StickCalibration(bytes: Data([0xFF, 0xFF, 0xFF, 1, 2, 3, 4, 5, 6])))
    }

    func testUserCalibrationNeedsMagic() {
        let cal = Data(hex: "149882a3b4499b944b")!
        XCTAssertNotNil(StickCalibration(userBlock: Data([0xB2, 0xA1]) + cal))
        XCTAssertNil(StickCalibration(userBlock: Data([0x00, 0x00]) + cal))
    }

    func testBatteryGauge() {
        XCTAssertEqual(BatteryGauge.percent(millivolts: 3700), 100)
        XCTAssertEqual(BatteryGauge.percent(millivolts: 3279), 50)
        XCTAssertEqual(BatteryGauge.percent(millivolts: 3261), 45)
        XCTAssertEqual(BatteryGauge.percent(millivolts: 2000), 0)
    }

    func testOpticalMouseWrapsAndIgnoresLift() {
        var t = OpticalMouseTracker()
        XCTAssertNil(t.delta(x: 65530, y: 10, distance: 150))
        let d = t.delta(x: 4, y: 8, distance: 150)
        XCTAssertEqual(d?.dx, 10); XCTAssertEqual(d?.dy, -2)
        XCTAssertNil(t.delta(x: 500, y: 8, distance: 3100))
    }

    func testGyroBiasIsLearnedWhenStill() {
        var g = GyroBiasCalibrator(windowSize: 10, maxSpread: 5)
        for _ in 0..<10 { _ = g.process((12, -7, 3)) }
        let out = g.process((12, -7, 3))
        XCTAssertEqual(out.x, 0); XCTAssertEqual(out.y, 0); XCTAssertEqual(out.z, 0)
    }

    func testHatOpposingDirectionsCancel() {
        XCTAssertEqual(XboxBLE.hat([.up, .down]), 0)
        XCTAssertEqual(XboxBLE.hat([.up, .down, .left]), 7)
    }

    func testRumbleSequenceAdvancesHeader() {
        let a = HDRumble.packet(sequence: 1, low: 0.3, high: 0.3, model: .joyConRight)
        let b = HDRumble.packet(sequence: 2, low: 0.3, high: 0.3, model: .joyConRight)
        XCTAssertEqual(a.count, 17)
        XCTAssertNotEqual(a[1], b[1])
        XCTAssertEqual(HDRumble.packet(sequence: 0, low: 1, high: 0, model: .proController).count, 33)
    }

    func testLedPatterns() {
        XCTAssertEqual(Switch2Command.ledMask(player: 0), 0x01)
        XCTAssertEqual(Switch2Command.ledMask(player: 3), 0x0F)
    }
}
