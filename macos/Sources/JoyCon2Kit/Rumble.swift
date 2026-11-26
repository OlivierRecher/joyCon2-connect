import Foundation

/// HD-rumble packets for the voice-coil actuators (encoding from SDL's SDL_hidapi_switch2.c).
public enum HDRumble {
    public static let highFrequency: UInt16 = 0x187
    public static let lowFrequency: UInt16 = 0x112
    /// SDL caps the 16-bit amplitude here; beyond it the actuators get violent.
    public static let maxAmplitude16: Double = 29000

    /// One 5-byte sub-frame: bits 0-9 high freq, 10-19 high amp, 20-29 low freq, 30-39 low amp.
    /// Amplitudes are 16-bit like SDL's; only their top 10 bits are sent.
    public static func subframe(highFreq hf: UInt16, highAmp ha: UInt16,
                                lowFreq lf: UInt16, lowAmp la: UInt16) -> [UInt8] {
        [
            UInt8(hf & 0xFF),
            UInt8(((ha >> 4) & 0xFC) | ((hf >> 8) & 0x03)),
            UInt8(truncatingIfNeeded: (ha >> 12) | (lf << 4)),
            UInt8((la & 0xC0) | ((lf >> 4) & 0x3F)),
            UInt8(la >> 8),
        ]
    }

    public static func amplitude16(_ strength: Double) -> UInt16 {
        UInt16((min(1, max(0, strength)) * maxAmplitude16).rounded())
    }

    /// Full write for the vibration characteristic. `low`/`high` are a game's strong/weak
    /// motor strengths (0...1). `sequence` must advance every packet or the controller drops it.
    public static func packet(sequence: UInt8, low: Double, high: Double, model: ControllerModel) -> Data {
        if model == .gameCube {
            // One on/off motor: 0x01 on, 0x02 brake.
            let on = max(low, high) > 0.05
            return Data([0x00, 0x50 | (sequence & 0x0F), on ? 0x01 : 0x02, 0x00, 0x00])
        }
        let sub = subframe(highFreq: highFrequency, highAmp: amplitude16(high),
                           lowFreq: lowFrequency, lowAmp: amplitude16(low))
        var group = [0x50 | (sequence & 0x0F)]
        group += sub + sub + sub
        var out = Data([0x00])
        out.append(contentsOf: group)
        if model == .proController { out.append(contentsOf: group) }
        return out
    }
}
