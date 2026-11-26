import JoyCon2Kit
import SwiftUI

struct MenuContent: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            if model.power != .on {
                BluetoothProblem(power: model.power)
            } else if model.players.isEmpty {
                PairingHint()
            } else {
                ScrollView {
                    VStack(spacing: 10) {
                        ForEach(model.players) { PlayerCard(player: $0) }
                    }
                }
                .frame(maxHeight: 460)
                .fixedSize(horizontal: false, vertical: true)
                Text("Pour ajouter une manette, maintenez son bouton SYNC.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Divider()
            OutputStatus()
            footer
        }
        .padding(14)
        .frame(width: 360)
    }

    private var header: some View {
        HStack(alignment: .firstTextBaseline) {
            VStack(alignment: .leading, spacing: 2) {
                Text("JoyCon2 Connect").font(.headline)
                Text(model.statusText).font(.subheadline).foregroundStyle(.secondary)
            }
            Spacer()
            if model.power == .on && model.players.isEmpty {
                ProgressView().controlSize(.small)
            }
        }
    }

    private var footer: some View {
        HStack {
            SettingsLink { Text("Réglages…") }
                .simultaneousGesture(TapGesture().onEnded { NSApp.activate() })
            Spacer()
            Button("Quitter") { NSApp.terminate(nil) }
                .keyboardShortcut("q")
        }
        .buttonStyle(.borderless)
    }
}

/// First-run / empty state: the only thing a new user needs to know.
private struct PairingHint: View {
    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Label {
                Text("Maintenez le petit bouton **SYNC** de la manette jusqu'à ce que ses voyants défilent.")
            } icon: {
                Image(systemName: "dot.radiowaves.left.and.right").foregroundStyle(.tint)
            }
            Label {
                Text("Déjà associée à ce Mac ? Appuyez simplement sur n'importe quel bouton.")
            } icon: {
                Image(systemName: "hand.tap").foregroundStyle(.tint)
            }
            Label {
                Text("Ne l'ajoutez **pas** dans Réglages Système › Bluetooth : l'app s'occupe de tout.")
            } icon: {
                Image(systemName: "exclamationmark.triangle").foregroundStyle(.orange)
            }
            .font(.callout)
        }
        .padding(12)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
    }
}

private struct BluetoothProblem: View {
    let power: BluetoothManager.Power
    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: "bolt.horizontal.circle").font(.title2).foregroundStyle(.orange)
            VStack(alignment: .leading, spacing: 6) {
                switch power {
                case .off: Text("Activez le Bluetooth pour connecter vos manettes.")
                case .unauthorized:
                    Text("JoyCon2 Connect a besoin de l'accès au Bluetooth.")
                    Button("Ouvrir les réglages") {
                        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Bluetooth")!)
                    }
                default: Text("Bluetooth en cours d'initialisation…")
                }
            }
        }
        .padding(12)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
    }
}

private struct OutputStatus: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            row(icon: "gamecontroller", title: "Manette virtuelle Xbox", state: padState)
            row(icon: "gyroscope", title: "Serveur DSU (mouvement)", state: dsuState)
            if model.virtualPad == .missingEntitlement {
                Text("Cette version n'est pas signée avec le droit « HID Virtual Device » : les jeux ne voient pas la manette. Les émulateurs fonctionnent via DSU (127.0.0.1:26760).")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var padState: (String, Color) {
        guard model.settings.virtualGamepad else { return ("désactivée", .secondary) }
        switch model.virtualPad {
        case .available: return ("active", .green)
        case .missingEntitlement: return ("indisponible", .orange)
        case .unknown: return ("en attente", .secondary)
        }
    }

    private var dsuState: (String, Color) {
        guard model.settings.dsuServer else { return ("désactivé", .secondary) }
        if model.dsuRunning { return (":26760", .green) }
        return (model.dsuError == nil ? "démarrage" : "erreur", model.dsuError == nil ? .secondary : .red)
    }

    private func row(icon: String, title: String, state: (String, Color)) -> some View {
        HStack {
            Image(systemName: icon).frame(width: 18).foregroundStyle(.secondary)
            Text(title)
            Spacer()
            Circle().fill(state.1).frame(width: 7, height: 7)
            Text(state.0).foregroundStyle(.secondary)
        }
        .font(.callout)
    }
}
