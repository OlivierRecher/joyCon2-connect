import SwiftUI

@main
struct JoyCon2ConnectApp: App {
    @StateObject private var model = AppModel()

    var body: some Scene {
        MenuBarExtra {
            MenuContent()
                .environmentObject(model)
        } label: {
            Image(systemName: model.players.isEmpty ? "gamecontroller" : "gamecontroller.fill")
                .accessibilityLabel("JoyCon2 Connect")
        }
        .menuBarExtraStyle(.window)

        Settings {
            SettingsView()
                .environmentObject(model)
        }
    }
}
