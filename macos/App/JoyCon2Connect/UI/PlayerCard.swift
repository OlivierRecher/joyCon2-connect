import JoyCon2Kit
import SwiftUI

struct PlayerCard: View {
    @EnvironmentObject private var model: AppModel
    let player: PlayerSnapshot

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                PlayerLEDs(player: player.id)
                VStack(alignment: .leading, spacing: 1) {
                    Text("Joueur \(player.id + 1)").font(.headline)
                    Text(layoutName).font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                actions
            }
            ForEach(player.members) { MemberRow(member: $0) }
            LiveInput(state: player.state)
        }
        .padding(12)
        .background(.background.secondary, in: RoundedRectangle(cornerRadius: 12))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(.separator))
    }

    private var layoutName: String {
        switch player.layout {
        case .full: return player.members.first?.model.displayName ?? "Manette"
        case .dual: return "Paire de Joy-Con"
        case .singleLeft: return "Joy-Con (G) à l'horizontale"
        case .singleRight: return "Joy-Con (D) à l'horizontale"
        }
    }

    private var actions: some View {
        Menu {
            Button("Identifier (vibration + voyants)") { model.identify(player.id) }
            if player.layout == .dual {
                Button("Séparer les deux Joy-Con") { model.split(player.id) }
            }
            ForEach(model.mergeCandidates(for: player)) { other in
                Button("Associer au joueur \(other.id + 1)") { model.merge(player.id, other.id) }
            }
            let joyCons = player.members.filter { $0.model.isJoyCon && $0.connected }
            if !joyCons.isEmpty {
                Divider()
                ForEach(joyCons) { m in
                    Toggle("Mode souris — \(m.model.displayName)", isOn: Binding(
                        get: { m.mouseMode }, set: { _ in model.toggleMouse(m.id) }))
                }
            }
            Divider()
            ForEach(player.members.filter(\.connected)) { m in
                Button("Déconnecter \(m.model.displayName)") { model.disconnect(m.id) }
            }
        } label: {
            Image(systemName: "ellipsis.circle").imageScale(.large)
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
    }
}

/// The four player LEDs as the controller shows them.
private struct PlayerLEDs: View {
    let player: Int
    var body: some View {
        let mask = Switch2Command.ledMask(player: player)
        VStack(spacing: 2) {
            ForEach(0..<4, id: \.self) { i in
                Capsule()
                    .fill(mask & (1 << i) != 0 ? Color.green : Color.secondary.opacity(0.25))
                    .frame(width: 4, height: 6)
            }
        }
        .accessibilityLabel("Voyants joueur \(player + 1)")
    }
}

private struct MemberRow: View {
    let member: MemberSnapshot

    var body: some View {
        HStack(spacing: 8) {
            RoundedRectangle(cornerRadius: 3)
                .fill(accent)
                .frame(width: 10, height: 22)
            VStack(alignment: .leading, spacing: 0) {
                Text(member.model.displayName).font(.callout)
                Text(detail).font(.caption2).foregroundStyle(.secondary)
            }
            Spacer()
            if member.mouseMode {
                Image(systemName: "computermouse").foregroundStyle(.tint).help("Mode souris actif")
            }
            if member.connected {
                Label("\(member.battery) %", systemImage: batteryIcon)
                    .labelStyle(.titleAndIcon)
                    .font(.caption)
                    .foregroundStyle(member.battery <= 10 && !member.charging ? .red : .secondary)
            } else {
                Label("Reconnexion…", systemImage: "antenna.radiowaves.left.and.right.slash")
                    .font(.caption).foregroundStyle(.orange)
            }
        }
    }

    private var detail: String {
        guard member.connected else { return "Appuyez sur un bouton ou SYNC" }
        let rate = member.reportRate > 0 ? "\(Int(member.reportRate.rounded())) Hz" : "…"
        return member.calibrated ? "\(rate) · calibration d'usine" : "\(rate) · calibration auto"
    }

    private var accent: Color {
        if let hex = member.accentHex, let v = UInt32(hex, radix: 16), v != 0xFFFFFF {
            return Color(red: Double(v >> 16 & 0xFF) / 255, green: Double(v >> 8 & 0xFF) / 255, blue: Double(v & 0xFF) / 255)
        }
        return member.model == .joyConLeft ? Color(red: 0, green: 0.6, blue: 0.9) :
               member.model == .joyConRight ? Color(red: 1, green: 0.35, blue: 0.3) : .gray
    }

    private var batteryIcon: String {
        if member.charging { return "battery.100.bolt" }
        switch member.battery {
        case 76...: return "battery.100"
        case 51...75: return "battery.75"
        case 26...50: return "battery.50"
        case 11...25: return "battery.25"
        default: return "battery.0"
        }
    }
}

/// Minimal live test: both sticks, both triggers and the pressed buttons.
private struct LiveInput: View {
    let state: GamepadState

    var body: some View {
        HStack(spacing: 12) {
            StickDot(value: state.leftStick, pressed: state.buttons.contains(.ls))
            TriggerBar(value: state.leftTrigger)
            Text(pressedNames)
                .font(.caption.monospaced())
                .foregroundStyle(.secondary)
                .frame(maxWidth: .infinity)
                .lineLimit(1)
            TriggerBar(value: state.rightTrigger)
            StickDot(value: state.rightStick, pressed: state.buttons.contains(.rs))
        }
        .frame(height: 30)
        .accessibilityHidden(true)
    }

    private var pressedNames: String {
        let names: [(PadButtons, String)] = [
            (.south, "A"), (.east, "B"), (.west, "X"), (.north, "Y"), (.lb, "LB"), (.rb, "RB"),
            (.back, "View"), (.start, "Menu"), (.guide, "Xbox"), (.share, "Share"),
            (.up, "↑"), (.down, "↓"), (.left, "←"), (.right, "→"), (.c, "C"), (.gl, "GL"), (.gr, "GR"),
        ]
        let pressed = names.filter { state.buttons.contains($0.0) }.map(\.1)
        return pressed.isEmpty ? "—" : pressed.joined(separator: " ")
    }
}

private struct StickDot: View {
    let value: StickValue
    let pressed: Bool
    var body: some View {
        ZStack {
            Circle().strokeBorder(.secondary.opacity(0.4))
            Circle()
                .fill(pressed ? Color.accentColor : Color.primary)
                .frame(width: 7, height: 7)
                .offset(x: value.x * 11, y: -value.y * 11)
        }
        .frame(width: 30, height: 30)
    }
}

private struct TriggerBar: View {
    let value: Double
    var body: some View {
        ZStack(alignment: .bottom) {
            Capsule().fill(.secondary.opacity(0.2))
            Capsule().fill(Color.accentColor).frame(height: 30 * value)
        }
        .frame(width: 5, height: 30)
    }
}
