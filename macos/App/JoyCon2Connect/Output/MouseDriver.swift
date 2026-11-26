import ApplicationServices
import CoreGraphics
import Foundation

/// Moves the system pointer with the Joy-Con 2 optical sensor. Requires the Accessibility
/// permission (System Settings › Privacy & Security › Accessibility).
final class MouseDriver {
    var sensitivity: Double = 0.35   // sensor counts → points (~1550 CPI sensor)
    private var leftDown = false
    private var rightDown = false
    private var remainder = (x: 0.0, y: 0.0)

    static var isTrusted: Bool { AXIsProcessTrusted() }

    static func requestPermission() {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        _ = AXIsProcessTrustedWithOptions([key: true] as CFDictionary)
    }

    func move(dx: Int, dy: Int) {
        guard dx != 0 || dy != 0 else { return }
        let fx = Double(dx) * sensitivity + remainder.x
        let fy = Double(dy) * sensitivity + remainder.y
        let ix = fx.rounded(.towardZero), iy = fy.rounded(.towardZero)
        remainder = (fx - ix, fy - iy)
        guard ix != 0 || iy != 0 else { return }
        let current = CGEvent(source: nil)?.location ?? .zero
        let bounds = CGDisplayBounds(CGMainDisplayID()).union(Self.allDisplaysBounds())
        let target = CGPoint(x: min(max(current.x + ix, bounds.minX), bounds.maxX - 1),
                             y: min(max(current.y + iy, bounds.minY), bounds.maxY - 1))
        let type: CGEventType = leftDown ? .leftMouseDragged : (rightDown ? .rightMouseDragged : .mouseMoved)
        let e = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: target, mouseButton: .left)
        e?.setIntegerValueField(.mouseEventDeltaX, value: Int64(ix))
        e?.setIntegerValueField(.mouseEventDeltaY, value: Int64(iy))
        e?.post(tap: .cghidEventTap)
    }

    func setButtons(left: Bool, right: Bool) {
        let pos = CGEvent(source: nil)?.location ?? .zero
        if left != leftDown {
            leftDown = left
            CGEvent(mouseEventSource: nil, mouseType: left ? .leftMouseDown : .leftMouseUp,
                    mouseCursorPosition: pos, mouseButton: .left)?.post(tap: .cghidEventTap)
        }
        if right != rightDown {
            rightDown = right
            CGEvent(mouseEventSource: nil, mouseType: right ? .rightMouseDown : .rightMouseUp,
                    mouseCursorPosition: pos, mouseButton: .right)?.post(tap: .cghidEventTap)
        }
    }

    /// Stick → scroll wheel (lines per report scaled by deflection).
    func scroll(x: Double, y: Double) {
        let sy = Int32((y * 6).rounded()), sx = Int32((x * 6).rounded())
        guard sx != 0 || sy != 0 else { return }
        CGEvent(scrollWheelEvent2Source: nil, units: .pixel, wheelCount: 2, wheel1: sy, wheel2: sx, wheel3: 0)?
            .post(tap: .cghidEventTap)
    }

    func releaseAll() { setButtons(left: false, right: false) }

    private static func allDisplaysBounds() -> CGRect {
        var count: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &count)
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        CGGetActiveDisplayList(count, &ids, &count)
        return ids.reduce(CGRect.null) { $0.union(CGDisplayBounds($1)) }
    }
}
