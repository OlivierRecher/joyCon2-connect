import SwiftUI

struct SettingsView: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        TabView {
            general.tabItem { Label("Général", systemImage: "gearshape") }
            controls.tabItem { Label("Commandes", systemImage: "gamecontroller") }
            diagnostics.tabItem { Label("Journal", systemImage: "list.bullet.rectangle") }
        }
        .frame(width: 480, height: 380)
    }

    private var general: some View {
        Form {
            Toggle("Ouvrir à la connexion", isOn: $model.launchAtLogin)
            Toggle("Associer automatiquement un Joy-Con gauche et un droit", isOn: $model.settings.autoPairJoyCons)
            Toggle(isOn: $model.settings.rememberControllers) {
                Text("Mémoriser les manettes (reconnexion par simple bouton)")
                Text("Après un appui sur SYNC, la manette retient ce Mac. Elle oubliera alors la console Switch 2 : il suffira d'y refaire SYNC ou de remettre les Joy-Con sur ses rails.")
            }
            Section("Sorties") {
                Toggle(isOn: $model.settings.virtualGamepad) {
                    Text("Manette virtuelle Xbox (jeux, Steam, navigateurs)")
                    Text("Nécessite une version signée avec le droit HID Virtual Device.")
                }
                Toggle(isOn: $model.settings.dsuServer) {
                    Text("Serveur DSU sur 127.0.0.1:26760")
                    Text("Gyroscope et boutons pour Dolphin, Cemu, Ryujinx, Citra, PCSX2…")
                }
            }
        }
        .formStyle(.grouped)
    }

    private var controls: some View {
        Form {
            Toggle(isOn: $model.settings.nintendoLayout) {
                Text("Disposition Nintendo (A envoie A)")
                Text("Par défaut, la disposition est positionnelle : le bouton du bas (B) devient A, comme sur Steam.")
            }
            LabeledContent("Zone morte des sticks") {
                Slider(value: $model.settings.deadZone, in: 0...0.3) { EmptyView() }
                Text("\(Int(model.settings.deadZone * 100)) %").monospacedDigit().frame(width: 40)
            }
            LabeledContent("Intensité des vibrations") {
                Slider(value: $model.settings.rumbleStrength, in: 0...1) { EmptyView() }
                Text("\(Int(model.settings.rumbleStrength * 100)) %").monospacedDigit().frame(width: 40)
            }
            LabeledContent("Vitesse du mode souris") {
                Slider(value: $model.settings.mouseSensitivity, in: 0.1...1.5) { EmptyView() }
                Text(String(format: "%.2f", model.settings.mouseSensitivity)).monospacedDigit().frame(width: 40)
            }
            Text("Mode souris : posez un Joy-Con 2 sur la tranche. R/L = clic, ZR/ZL = clic droit, stick = défilement.")
                .font(.caption).foregroundStyle(.secondary)
        }
        .formStyle(.grouped)
    }

    private var diagnostics: some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 2) {
                    ForEach(Array(model.log.enumerated()), id: \.offset) { i, line in
                        Text(line).font(.caption.monospaced()).textSelection(.enabled).id(i)
                    }
                }
                .padding(8)
            }
            .onChange(of: model.log.count) { _, n in proxy.scrollTo(n - 1, anchor: .bottom) }
        }
    }
}
