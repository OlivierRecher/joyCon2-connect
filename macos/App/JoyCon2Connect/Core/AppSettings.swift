import Foundation

struct AppSettings: Codable, Equatable {
    /// Merge a left and a right Joy-Con into one controller, like the console does.
    var autoPairJoyCons = true
    /// Store this Mac in the controller after SYNC so any button reconnects it.
    var rememberControllers = true
    var virtualGamepad = true
    var dsuServer = true
    var deadZone = 0.08
    var rumbleStrength = 0.7
    /// Label-based layout (A sends A) instead of positional (bottom button sends A).
    var nintendoLayout = false
    var mouseSensitivity = 0.35

    private static let key = "settings.v1"

    static func load() -> AppSettings {
        guard let data = UserDefaults.standard.data(forKey: key),
              let s = try? JSONDecoder().decode(AppSettings.self, from: data) else { return AppSettings() }
        return s
    }

    func save() {
        if let data = try? JSONEncoder().encode(self) { UserDefaults.standard.set(data, forKey: Self.key) }
    }
}
